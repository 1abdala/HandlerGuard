using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Common;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Infrastructure.Services;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Infrastructure.Agent;

public enum InvestigationStatus
{
    Running,
    Completed,
    Failed,
}

public sealed class Investigation
{
    private readonly object _gate = new();
    private readonly List<AgentStep> _steps = [];

    public Investigation(string id, DateTimeOffset startedAt, string requestedBy)
    {
        Id = id;
        StartedAt = startedAt;
        RequestedBy = requestedBy;
    }

    public string Id { get; }

    /// <summary>Machine session the investigation belongs to (null if none was active).</summary>
    public int? SessionId { get; init; }

    public DateTimeOffset StartedAt { get; }

    public string RequestedBy { get; }

    public InvestigationStatus Status { get; set; } = InvestigationStatus.Running;

    public string? Error { get; set; }

    public StoredReport? Report { get; set; }

    public RecoveryProposalResult? Proposal { get; set; }

    public IReadOnlyList<AgentStep> Steps
    {
        get
        {
            lock (_gate)
            {
                return [.. _steps];
            }
        }
    }

    public AgentStep AddStep(string kind, string title, string detail, string status, DateTimeOffset at, double? durationMs = null)
    {
        lock (_gate)
        {
            var step = new AgentStep(_steps.Count + 1, kind, title, detail, status, at, durationMs);
            _steps.Add(step);
            return step;
        }
    }
}

public sealed record InvestigationView(string Id, string Status, DateTimeOffset StartedAt, string RequestedBy, IReadOnlyList<AgentStep> Steps, StoredReport? Report, RecoveryProposalResult? Proposal, string? Error);

/// <summary>
/// Runs one investigation: collects evidence by calling the diagnostic tools, derives the diagnosis with deterministic
/// rules, optionally has the LLM explain it (checked against the evidence), saves the report and prepares a *pending* recovery proposal.
/// </summary>
public sealed class DiagnosticAgent
{
    private readonly IDiagnosticDataSource _data;
    private readonly IRecoveryProposer _proposer;
    private readonly ReportStore _reports;
    private readonly ILlmNarrator _narrator;
    private readonly IRealtimeNotifier _notifier;
    private readonly IMachineContext _context;
    private readonly TimeProvider _time;
    private readonly ILogger<DiagnosticAgent> _logger;

    public DiagnosticAgent(
        IDiagnosticDataSource data,
        IRecoveryProposer proposer,
        ReportStore reports,
        ILlmNarrator narrator,
        IRealtimeNotifier notifier,
        IMachineContext context,
        TimeProvider time,
        ILogger<DiagnosticAgent> logger)
    {
        _data = data;
        _proposer = proposer;
        _reports = reports;
        _narrator = narrator;
        _notifier = notifier;
        _context = context;
        _time = time;
        _logger = logger;
    }

    public async Task RunAsync(Investigation run, CancellationToken ct)
    {
        var toolbox = new DiagnosticToolbox(_data, _proposer, _time) { ProposedBy = "diagnostic-agent" };
        toolbox.ToolCompleted += call => _ = PublishToolAsync(run, call);
        try
        {
            if (_context.SessionId is null)
            {
                throw new ConflictException("Start the simulation before running a diagnosis.", "no_session");
            }

            await StepAsync(run, "info", "Investigation started", $"Requested by {run.RequestedBy}. The agent can read telemetry and alarms but cannot change the machine.", "ok", ct).ConfigureAwait(false);

            // 1. Evidence: the agent investigates by calling the tools (each call appears in the timeline).
            var evidence = toolbox.CollectEvidence();

            // 2. Deterministic analysis is the foundation of the diagnosis.
            await StepAsync(run, "analysis", "Applying diagnostic rules", "Scoring the vacuum-leak, axis-drift and vision-timeout hypotheses against the evidence.", "running", ct).ConfigureAwait(false);
            var report = DiagnosticRuleEngine.Analyze(evidence, _data.Options, _time.GetUtcNow());
            await StepAsync(run, "analysis", "Diagnosis", $"{report.Verdict}: {report.DetectedIssue} (confidence {report.Confidence.ToString("0.00", CultureInfo.InvariantCulture)})", "ok", ct).ConfigureAwait(false);

            // 3. Optional LLM explanation, validated against the evidence.
            var mode = "Deterministic";
            var source = "deterministic";
            string? note = null;
            if (_narrator.IsConfigured)
            {
                await StepAsync(run, "llm", "Asking the language model to explain the findings", $"Model {_narrator.Model}; it may call the read-only tools to verify details.", "running", ct).ConfigureAwait(false);
                var narration = await _narrator.NarrateAsync(report, toolbox, ct).ConfigureAwait(false);
                if (narration.Text is null)
                {
                    note = $"LLM unavailable: {narration.Error}";
                    await StepAsync(run, "llm", "LLM explanation unavailable", $"{narration.Error} Using the deterministic explanation.", "error", ct).ConfigureAwait(false);
                }
                else
                {
                    var grounding = GroundingValidator.Validate(narration.Text, EvidenceNumbers(toolbox, report), KnownCodes(toolbox, report));
                    if (grounding.IsGrounded)
                    {
                        report = report with { Explanation = narration.Text };
                        mode = "LlmAssisted";
                        source = "llm";
                        await StepAsync(run, "llm", "LLM explanation accepted", "Every number and alarm code in the text matches tool evidence.", "ok", ct).ConfigureAwait(false);
                    }
                    else
                    {
                        source = "deterministic (LLM text rejected)";
                        note = $"LLM explanation rejected: {grounding.Describe()}";
                        await StepAsync(run, "llm", "LLM explanation rejected", $"{grounding.Describe()}. Using the deterministic explanation.", "error", ct).ConfigureAwait(false);
                    }
                }
            }

            var stored = await _reports.SaveAsync(report, run.Steps, mode, source, note, _narrator.IsConfigured ? _narrator.Model : null, ct).ConfigureAwait(false);
            toolbox.ReportId = stored.Id.ToString(CultureInfo.InvariantCulture);

            // 4. Prepare (never execute) a recovery proposal when the machine is faulted and a known fix applies.
            if (report.Verdict == DiagnosticVerdict.FaultIdentified && report.RecommendedRecovery is { } action)
            {
                await StepAsync(run, "proposal", "Preparing recovery proposal", $"{FaultCatalog.GetAction(action).DisplayName}: waits for operator approval.", "running", ct).ConfigureAwait(false);
                var reason = $"{report.SuspectedRootCause} Confidence {report.Confidence.ToString("0.00", CultureInfo.InvariantCulture)}.";
                run.Proposal = await toolbox.ProposeRecoveryAsync(action.ToString(), reason, ct).ConfigureAwait(false);
                await StepAsync(run, "proposal", run.Proposal.Created ? "Proposal pending operator approval" : "Proposal not created", run.Proposal.Message, run.Proposal.Created ? "ok" : "error", ct).ConfigureAwait(false);
            }
            else if (report.Verdict == DiagnosticVerdict.EarlyWarning)
            {
                await StepAsync(run, "proposal", "No recovery proposed yet", "The machine has not faulted; a recovery can only be proposed for a halted machine.", "ok", ct).ConfigureAwait(false);
            }

            await _reports.UpdateStepsAsync(stored.Id, run.Steps, ct).ConfigureAwait(false);
            run.Report = await _reports.GetAsync(stored.Id, ct).ConfigureAwait(false);
            run.Status = InvestigationStatus.Completed;
            await _notifier.SendAsync("reportReady", ToView(run), ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Investigation {Id} failed", run.Id);
            run.Status = InvestigationStatus.Failed;
            run.Error = ex is DomainException ? ex.Message : "The investigation failed unexpectedly. See server logs.";
            await StepAsync(run, "error", "Investigation failed", run.Error, "error", CancellationToken.None).ConfigureAwait(false);
            await _notifier.SendAsync("reportReady", ToView(run), CancellationToken.None).ConfigureAwait(false);
        }
    }

    public static InvestigationView ToView(Investigation r) =>
        new(r.Id, r.Status.ToString(), r.StartedAt, r.RequestedBy, r.Steps, r.Report, r.Proposal, r.Error);

    private async Task PublishToolAsync(Investigation run, ToolCallRecord call)
    {
        var step = run.AddStep("tool", $"{call.Name}{ShortArgs(call.Arguments)}", call.Summary, call.Success ? "ok" : "error", call.At, call.DurationMs);
        await SendStepAsync(run, step).ConfigureAwait(false);
    }

    private async Task StepAsync(Investigation run, string kind, string title, string detail, string status, CancellationToken ct)
    {
        var step = run.AddStep(kind, title, detail, status, _time.GetUtcNow());
        await SendStepAsync(run, step, ct).ConfigureAwait(false);
    }

    private async Task SendStepAsync(Investigation run, AgentStep step, CancellationToken ct = default)
    {
        try
        {
            await _notifier.SendAsync("agentProgress", new { investigationId = run.Id, step }, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not push agent progress");
        }
    }

    private static string ShortArgs(string args) => args == "{}" ? string.Empty : " " + args;

    private static IEnumerable<double> EvidenceNumbers(DiagnosticToolbox toolbox, DiagnosticReport report)
    {
        var text = new List<string> { JsonSerializer.Serialize(report, Json.Options) };
        text.AddRange(toolbox.Calls.Where(c => c.Result is not null).Select(c => JsonSerializer.Serialize(c.Result, Json.Options)));
        // Remove ISO timestamps first so their digits do not make arbitrary numbers look grounded.
        var iso = new Regex(@"\d{4}-\d{2}-\d{2}T[\d:.+\-Z]+");
        foreach (var t in text)
        {
            foreach (Match m in Regex.Matches(iso.Replace(t, " "), @"(?<![\w.])-?\d+(?:\.\d+)?"))
            {
                yield return double.Parse(m.Value, CultureInfo.InvariantCulture);
            }
        }
    }

    private static IEnumerable<string> KnownCodes(DiagnosticToolbox toolbox, DiagnosticReport report)
    {
        var text = JsonSerializer.Serialize(report, Json.Options) + string.Concat(toolbox.Calls.Where(c => c.Result is not null).Select(c => JsonSerializer.Serialize(c.Result, Json.Options)));
        return Regex.Matches(text, @"[A-Z]{2,}(?:_[A-Z0-9]+)+").Select(m => m.Value).Distinct();
    }
}

/// <summary>Starts investigations in the background (one at a time) and keeps recent ones for the UI to poll.</summary>
public sealed class InvestigationService
{
    private readonly Dictionary<string, Investigation> _runs = [];
    private readonly object _gate = new();
    private readonly DiagnosticAgent _agent;
    private readonly TimeProvider _time;
    private readonly IMachineContext _context;

    public InvestigationService(DiagnosticAgent agent, TimeProvider time, IMachineContext context)
    {
        _agent = agent;
        _time = time;
        _context = context;
    }

    public Investigation Start(string requestedBy)
    {
        Investigation run;
        lock (_gate)
        {
            if (_runs.Values.Any(r => r.Status == InvestigationStatus.Running))
            {
                throw new ConflictException("A diagnostic investigation is already running.", "investigation_running");
            }

            run = new Investigation(Guid.NewGuid().ToString("N")[..12], _time.GetUtcNow(), requestedBy) { SessionId = _context.SessionId };
            _runs[run.Id] = run;
            foreach (var old in _runs.Values.OrderBy(r => r.StartedAt).SkipLast(20).ToList())
            {
                _runs.Remove(old.Id);
            }
        }

        _ = Task.Run(() => _agent.RunAsync(run, CancellationToken.None));
        return run;
    }

    public Investigation Get(string id)
    {
        lock (_gate)
        {
            return _runs.TryGetValue(id, out var r) ? r : throw new NotFoundException($"Investigation {id} not found.", "investigation_not_found");
        }
    }

    public Investigation? Latest()
    {
        lock (_gate)
        {
            // A reset or a new session starts from a clean slate: an old session's investigation is not "current".
            var current = _context.SessionId;
            return _runs.Values.Where(r => r.SessionId == current).OrderByDescending(r => r.StartedAt).FirstOrDefault();
        }
    }
}
