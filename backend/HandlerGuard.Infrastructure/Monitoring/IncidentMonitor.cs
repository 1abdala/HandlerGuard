using System.Threading.Channels;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Monitoring;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Infrastructure.Agent;
using HandlerGuard.Infrastructure.Email;
using HandlerGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HandlerGuard.Infrastructure.Monitoring;

/// <summary>
/// Watches the running machine and the backend. Detection is plain code on a queue, so it never delays the simulation.
/// Each incident gets one investigation by the rules and one by the model, side by side. The email goes out as soon as the
/// rules finish. Another one follows only if the warning becomes a fault, or if the model later disagrees with the rules.
/// It can lead to a pending proposal, never to a recovery.
/// </summary>
public sealed class IncidentMonitor : BackgroundService, IMachineEventHandler, IMachineSnapshotObserver
{
    private static readonly TimeSpan BackendPoll = TimeSpan.FromSeconds(1);

    private readonly Channel<object> _inbox = Channel.CreateUnbounded<object>(new UnboundedChannelOptions { SingleReader = true });
    private readonly MonitorOptions _options;
    private readonly IncidentTracker _tracker;
    private readonly IncidentStore _store;
    private readonly InvestigationService _rules;
    private readonly IModelDiagnoser _model;
    private readonly IEmailSender _email;
    private readonly IDiagnosticDataSource _data;
    private readonly IMachineContext _context;
    private readonly BackendErrorLog _errors;
    private readonly TimeProvider _time;
    private readonly ILogger<IncidentMonitor> _logger;
    private readonly List<Task> _work = [];

    private OpenIncident? _machine;
    private int? _backendId;
    private readonly Dictionary<BackendError, int> _backendCounts = [];
    private DateTimeOffset _lastBackendError = DateTimeOffset.MinValue;

    public IncidentMonitor(
        IOptions<MonitorOptions> options,
        IncidentStore store,
        InvestigationService rules,
        IModelDiagnoser model,
        IEmailSender email,
        IDiagnosticDataSource data,
        IMachineContext context,
        BackendErrorLog errors,
        TimeProvider time,
        ILogger<IncidentMonitor> logger)
    {
        _options = options.Value;
        _store = store;
        _rules = rules;
        _model = model;
        _email = email;
        _data = data;
        _context = context;
        _errors = errors;
        _time = time;
        _logger = logger;
        _tracker = new IncidentTracker(
            new AnomalyDetector(data.Options, _options.ConfirmSimSeconds),
            new IncidentTrackerSettings(_options.ConfirmSimSeconds, _options.ClearSimSeconds, TimeSpan.FromSeconds(_options.CooldownSeconds)),
            time);
    }

    public Task ObserveAsync(MachineSnapshot snapshot, CancellationToken ct) => Post(snapshot);

    public Task HandleAsync(MachineEvent machineEvent, MachineSnapshot snapshot, CancellationToken ct) =>
        machineEvent.Type is EventType.SimulationReset or EventType.RecoveryCompleted or EventType.RecoveryFailed ? Post(machineEvent.Type) : Task.CompletedTask;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            return;
        }

        try
        {
            await _store.CloseInterruptedAsync(_time.GetUtcNow(), stoppingToken).ConfigureAwait(false);
            var poll = Task.Run(() => PollBackendAsync(stoppingToken), stoppingToken);
            await foreach (var item in _inbox.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await HandleAsync(item, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "The monitor could not handle {Item}", item.GetType().Name);
                }
            }

            await poll.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown. Running investigations share this token; wait so they do not outlive the database.
            await Task.WhenAll(_work).ConfigureAwait(false);
        }
    }

    private Task Post(object item)
    {
        if (_options.Enabled)
        {
            _inbox.Writer.TryWrite(item);
        }

        return Task.CompletedTask;
    }

    private async Task PollBackendAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(BackendPoll);
        while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
        {
            await Post(_errors.Drain()).ConfigureAwait(false);
        }
    }

    private async Task HandleAsync(object item, CancellationToken ct)
    {
        _work.RemoveAll(t => t.IsCompleted);
        switch (item)
        {
            case IReadOnlyList<BackendError> errors:
                await OnBackendAsync(errors, ct).ConfigureAwait(false);
                break;
            case MachineSnapshot s:
                await OnChangeAsync(_tracker.Observe(s), ct).ConfigureAwait(false);
                break;
            case EventType.RecoveryCompleted:
                await OnChangeAsync(_tracker.Recovered(), ct).ConfigureAwait(false);
                break;
            case EventType.SimulationReset:
                await OnChangeAsync(_tracker.SimulationReset(), ct).ConfigureAwait(false);
                break;
            case EventType.RecoveryFailed when _machine is { } open:
                // Still the same incident, but a second attempt needs a fresh report and proposal.
                open.Rules = Then(open.Rules, () => RunRulesAsync(open.Id, ct), ct);
                _work.Add(open.Rules);
                break;
        }
    }

    // ----- machine incidents -----

    private async Task OnChangeAsync(IncidentChange? change, CancellationToken ct)
    {
        switch (change?.Kind)
        {
            case IncidentChangeKind.Opened:
                var frozen = new FrozenDiagnosticDataSource(_data);
                var id = await CreateAsync("Machine", change.Severity, change.Signals, ct).ConfigureAwait(false);
                _machine = new OpenIncident(id);
                Start(_machine, frozen, [], ct);
                break;
            case IncidentChangeKind.Updated when _machine is { } open:
                await _store.UpdateAsync(open.Id, r => r.SignalsJson = IncidentStore.Serialize(change.Signals), ct).ConfigureAwait(false);
                break;
            case IncidentChangeKind.Escalated when _machine is { } open:
                await EscalateAsync(open, change, ct).ConfigureAwait(false);
                break;
            case IncidentChangeKind.Closed when _machine is { } open:
                _machine = null;
                await CloseAsync(open.Id, change.Reason!, ct).ConfigureAwait(false);
                break;
        }
    }

    private async Task EscalateAsync(OpenIncident open, IncidentChange change, CancellationToken ct)
    {
        // Set before the severity is stored: an email that is still being prepared and sees "Fault" then also sees these
        // rules, waits for them and reports the fault itself, so no follow-up is needed.
        open.Rules = Then(open.Rules, () => RunRulesAsync(open.Id, ct), ct);
        _work.Add(open.Rules);
        await _store.UpdateAsync(
            open.Id,
            r =>
            {
                r.Severity = change.Severity.ToString();
                r.EscalatedAt = _time.GetUtcNow();
                r.SignalsJson = IncidentStore.Serialize(change.Signals);
            },
            ct).ConfigureAwait(false);
        await _store.AuditAsync(open.Id, "IncidentEscalated", "The warning became a fault", ct).ConfigureAwait(false);

        _work.Add(Then(open.FirstEmail, () => SendFollowUpAsync(open, ct), ct));
    }

    private void Start(OpenIncident incident, FrozenDiagnosticDataSource frozen, IReadOnlyList<string> backendErrors, CancellationToken ct)
    {
        incident.Rules = Then(Task.CompletedTask, () => RunRulesAsync(incident.Id, ct), ct);
        var model = Then(Task.CompletedTask, () => RunModelAsync(incident.Id, frozen, backendErrors, ct), ct);
        incident.FirstEmail = Then(incident.Rules, () => SendFirstAsync(incident, ct), ct);
        _work.AddRange([incident.Rules, incident.FirstEmail, Then(Task.WhenAll(model, incident.FirstEmail), () => SendDisagreementAsync(incident, ct), ct)]);
    }

    private async Task RunRulesAsync(int id, CancellationToken ct)
    {
        var run = await _rules.RunAutomaticAsync("monitor", ct).ConfigureAwait(false);
        await _store.UpdateAsync(
            id,
            r =>
            {
                if (run.Report is not null)
                {
                    r.ReportId = run.Report.Id;
                    r.RuleError = null;
                }
                else
                {
                    r.RuleError ??= run.Error ?? "The rules could not run.";
                }

                r.ProposalId = int.TryParse(run.Proposal?.ProposalId, out var proposal) ? proposal : r.ProposalId;
            },
            ct).ConfigureAwait(false);
    }

    private async Task RunModelAsync(int id, FrozenDiagnosticDataSource frozen, IReadOnlyList<string> backendErrors, CancellationToken ct)
    {
        var limits = new ModelLimits(Math.Clamp(_options.MaxToolCalls, 1, 20), TimeSpan.FromSeconds(Math.Clamp(_options.ModelTimeoutSeconds, 5, 600)));
        ModelDiagnosis result;
        try
        {
            result = await _model.DiagnoseAsync(frozen, backendErrors, limits, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "The model diagnosis failed unexpectedly");
            result = new ModelDiagnosis(ModelDiagnosisStatus.Unavailable, _model.Model, Note: "The model diagnosis failed unexpectedly.");
        }

        if (result.ContextLength is { } size && size < _options.MinContextTokens)
        {
            _logger.LogWarning("The model runs with a context of {Size} tokens; at least {Min} is recommended (see README)", size, _options.MinContextTokens);
        }

        await _store.UpdateAsync(id, r => r.ModelJson = IncidentStore.Serialize(result), ct).ConfigureAwait(false);
    }

    private async Task CloseAsync(int id, string reason, CancellationToken ct)
    {
        await _store.UpdateAsync(
            id,
            r =>
            {
                r.Status = IncidentStatus.Closed;
                r.ClosedAt = _time.GetUtcNow();
                r.CloseReason = reason;
            },
            ct).ConfigureAwait(false);
        await _store.AuditAsync(id, "IncidentClosed", reason, ct).ConfigureAwait(false);
    }

    // ----- backend incidents -----

    private async Task OnBackendAsync(IReadOnlyList<BackendError> errors, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var quiet = TimeSpan.FromSeconds(_options.CooldownSeconds);
        if (errors.Count == 0)
        {
            if (_backendId is { } done && now - _lastBackendError >= quiet)
            {
                _backendId = null;
                _backendCounts.Clear();
                await CloseAsync(done, "No further backend errors", ct).ConfigureAwait(false);
            }

            return;
        }

        _lastBackendError = now;
        foreach (var e in errors)
        {
            _backendCounts[e] = _backendCounts.GetValueOrDefault(e) + 1;
        }

        var signals = _backendCounts.Select(x => new SignalSummary("backend", x.Key.ErrorType, IncidentSeverity.Warning, null, $"Error logged by {x.Key.Source}; details are in the server log.", x.Value)).ToList();
        if (_backendId is { } open)
        {
            await _store.UpdateAsync(open, r => r.SignalsJson = IncidentStore.Serialize(signals), ct).ConfigureAwait(false);
            return;
        }

        var id = await CreateAsync("Backend", IncidentSeverity.Warning, signals, ct).ConfigureAwait(false);
        _backendId = id;
        Start(new OpenIncident(id), new FrozenDiagnosticDataSource(_data), [.. signals.Select(s => $"{s.Code} x{s.Count}")], ct);
    }

    // ----- shared -----

    private Task<int> CreateAsync(string kind, IncidentSeverity severity, IReadOnlyList<SignalSummary> signals, CancellationToken ct) =>
        _store.CreateAsync(
            new IncidentRecord
            {
                Kind = kind,
                SessionId = _context.SessionId,
                Severity = severity.ToString(),
                SignalsJson = IncidentStore.Serialize(signals),
                OpenedAt = _time.GetUtcNow(),
                Email = EmailStatus.Pending,
            },
            ct);

    private async Task SendFirstAsync(OpenIncident incident, CancellationToken ct)
    {
        var dto = await ReadWithLatestRulesAsync(incident, ct).ConfigureAwait(false);
        incident.FirstEmailReportedFault = dto.Severity == nameof(IncidentSeverity.Fault);
        incident.DisagreementReported = Disagrees(dto);
        var (status, error) = await SendAsync(dto, IncidentEmailKind.First, ct).ConfigureAwait(false);
        await _store.UpdateAsync(incident.Id, r => (r.Email, r.EmailAt, r.EmailError) = (status, _time.GetUtcNow(), error), ct).ConfigureAwait(false);
        await _store.AuditAsync(incident.Id, $"IncidentEmail{status}", error, ct).ConfigureAwait(false);
    }

    private async Task SendFollowUpAsync(OpenIncident incident, CancellationToken ct)
    {
        if (incident.FirstEmailReportedFault)
        {
            return;
        }

        await incident.MailGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _store.UpdateAsync(incident.Id, r => r.FollowUp = EmailStatus.Pending, ct).ConfigureAwait(false);
            var dto = await ReadWithLatestRulesAsync(incident, ct).ConfigureAwait(false);
            incident.DisagreementReported |= Disagrees(dto);
            var (status, error) = await SendAsync(dto, IncidentEmailKind.BecameFault, ct).ConfigureAwait(false);
            await _store.UpdateAsync(incident.Id, r => (r.FollowUp, r.FollowUpAt, r.FollowUpError) = (status, _time.GetUtcNow(), error), ct).ConfigureAwait(false);
            await _store.AuditAsync(incident.Id, $"IncidentFollowUp{status}", error, ct).ConfigureAwait(false);
        }
        finally
        {
            incident.MailGate.Release();
        }
    }

    /// <summary>Runs once, after the model finished. Silent unless it disagrees and no earlier email of this incident said so.</summary>
    private async Task SendDisagreementAsync(OpenIncident incident, CancellationToken ct)
    {
        await incident.MailGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var dto = await ReadWithLatestRulesAsync(incident, ct).ConfigureAwait(false);
            if (incident.DisagreementReported || !Disagrees(dto))
            {
                return;
            }

            incident.DisagreementReported = true;
            await _store.UpdateAsync(incident.Id, r => r.Disagreement = EmailStatus.Pending, ct).ConfigureAwait(false);
            var (status, error) = await SendAsync(dto, IncidentEmailKind.ModelDisagrees, ct).ConfigureAwait(false);
            await _store.UpdateAsync(incident.Id, r => (r.Disagreement, r.DisagreementAt, r.DisagreementError) = (status, _time.GetUtcNow(), error), ct).ConfigureAwait(false);
            await _store.AuditAsync(incident.Id, $"IncidentDisagreement{status}", error, ct).ConfigureAwait(false);
        }
        finally
        {
            incident.MailGate.Release();
        }
    }

    private static bool Disagrees(IncidentDto dto) => dto.Comparison == nameof(DiagnosisComparison.Disagree);

    private async Task<IncidentDto> ReadWithLatestRulesAsync(OpenIncident incident, CancellationToken ct)
    {
        while (true)
        {
            var rules = incident.Rules;
            await rules.ConfigureAwait(false);
            var dto = await _store.GetAsync(incident.Id, ct).ConfigureAwait(false);
            if (ReferenceEquals(rules, incident.Rules))
            {
                return dto;
            }
        }
    }

    private async Task<(EmailStatus Status, string? Error)> SendAsync(IncidentDto dto, IncidentEmailKind kind, CancellationToken ct)
    {
        if (!_email.IsConfigured)
        {
            return (EmailStatus.NotConfigured, null);
        }

        var result = await _email.SendAsync(IncidentEmail.Compose(dto, kind), ct).ConfigureAwait(false);
        return result.Sent ? (EmailStatus.Sent, null) : (EmailStatus.Failed, result.Error);
    }

    /// <summary>Runs a step after another one. A failing step is logged and never stops the monitor or the next step.</summary>
    private Task Then(Task previous, Func<Task> step, CancellationToken ct) =>
        Task.Run(
            async () =>
            {
                await previous.ConfigureAwait(false);
                try
                {
                    await step().ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Shutdown.
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "An incident step failed");
                }
            },
            CancellationToken.None);

    private sealed class OpenIncident(int id)
    {
        private volatile Task _rules = Task.CompletedTask;

        public int Id { get; } = id;

        /// <summary>The latest rules run. Replaced when the incident escalates, so waiting on it gives the newest result.</summary>
        public Task Rules
        {
            get => _rules;
            set => _rules = value;
        }

        public Task FirstEmail { get; set; } = Task.CompletedTask;

        public bool FirstEmailReportedFault { get; set; }

        /// <summary>Later emails of one incident are prepared one at a time, so the same disagreement is not reported twice.</summary>
        public SemaphoreSlim MailGate { get; } = new(1, 1);

        public bool DisagreementReported { get; set; }
    }
}
