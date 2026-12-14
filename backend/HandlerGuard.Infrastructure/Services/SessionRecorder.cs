using HandlerGuard.Core.Application;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Infrastructure.Services;

/// <summary>
/// Persists machine sessions, fault events, alarms and telemetry summaries from the live simulation, and exposes the
/// current session/fault ids so reports and recovery proposals can be linked to them.
/// </summary>
public sealed class SessionRecorder : IMachineEventHandler, IMachineSnapshotObserver, IMachineContext, IHostedService
{
    private const double SummaryIntervalSec = 5.0;

    private readonly IDbContextFactory<HandlerGuardDbContext> _factory;
    private readonly IAuditLog _audit;
    private readonly TimeProvider _time;
    private readonly ILogger<SessionRecorder> _logger;
    private readonly object _gate = new();
    private readonly List<TelemetrySample> _window = [];
    private MachineSnapshot? _last;
    private double _windowStart;
    private double _lastSampleTime = -1;
    private int? _sessionId;
    private int? _openFaultEventId;

    public SessionRecorder(IDbContextFactory<HandlerGuardDbContext> factory, IAuditLog audit, TimeProvider time, ILogger<SessionRecorder> logger)
    {
        _factory = factory;
        _audit = audit;
        _time = time;
        _logger = logger;
    }

    public int? SessionId
    {
        get
        {
            lock (_gate)
            {
                return _sessionId;
            }
        }
    }

    public int? OpenFaultEventId
    {
        get
        {
            lock (_gate)
            {
                return _openFaultEventId;
            }
        }
    }

    // ----- lifecycle -----

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // Sessions left open by a crash/kill are closed explicitly instead of staying "running" forever.
        await using var db = await _factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        var open = await db.Sessions.Where(s => s.EndedAt == null).ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var s in open)
        {
            var lastSummary = await db.TelemetrySummaries.Where(t => t.SessionId == s.Id).OrderByDescending(t => t.At).Select(t => (DateTimeOffset?)t.At).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            s.EndedAt = lastSummary ?? s.StartedAt;
            s.EndReason = "interrupted";
            await CloseOpenFaultsAsync(db, s.Id, s.EndedAt.Value, cancellationToken).ConfigureAwait(false);
            await ResolveOpenProposalsAsync(db, s.Id, "interrupted", cancellationToken).ConfigureAwait(false);
        }

        if (open.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogWarning("Closed {Count} session(s) left open by an unclean shutdown", open.Count);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        MachineSnapshot? last;
        lock (_gate)
        {
            last = _last;
        }

        if (SessionId is not null && last is not null)
        {
            try
            {
                await CloseSessionAsync(last, "shutdown", cancellationToken).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                // The host tore the service provider down first. The session stays open in the database and is
                // closed as "interrupted" by the next start-up, so nothing is lost silently.
                try
                {
                    _logger.LogWarning("Could not close session {Id} cleanly during shutdown; it will be marked interrupted on next start", SessionId);
                }
                catch (Exception ex) when (ex is ObjectDisposedException or AggregateException)
                {
                    // Logging providers (e.g. the Windows event log) can be disposed by the same teardown; a log line
                    // that cannot be written must never turn a clean shutdown into an exception.
                }
            }
        }
    }

    // ----- events -----

    public async Task HandleAsync(MachineEvent e, MachineSnapshot snapshot, CancellationToken ct)
    {
        switch (e.Type)
        {
            case EventType.SimulationStarted:
                await OpenSessionAsync(e, ct).ConfigureAwait(false);
                break;
            case EventType.SimulationReset:
                MachineSnapshot? last;
                lock (_gate)
                {
                    last = _last;
                }

                if (SessionId is not null && last is not null)
                {
                    await CloseSessionAsync(last, "reset", ct).ConfigureAwait(false);
                }

                lock (_gate)
                {
                    _last = null;
                }

                break;
            case EventType.FaultInjected:
                await OnFaultInjectedAsync(e, snapshot, ct).ConfigureAwait(false);
                break;
            case EventType.MachineFaulted:
                await OnMachineFaultedAsync(e, snapshot, ct).ConfigureAwait(false);
                break;
            case EventType.FaultCleared:
                await OnFaultClearedAsync(e, ct).ConfigureAwait(false);
                break;
            case EventType.RecoveryCompleted:
                await OnRecoveryCompletedAsync(e, ct).ConfigureAwait(false);
                break;
            case EventType.AlarmRaised:
                await OnAlarmRaisedAsync(e, snapshot, ct).ConfigureAwait(false);
                break;
            case EventType.AlarmCleared:
                await OnAlarmClearedAsync(e, ct).ConfigureAwait(false);
                break;
        }
    }

    public async Task ObserveAsync(MachineSnapshot snapshot, CancellationToken ct)
    {
        List<TelemetrySample>? toSummarise = null;
        double from = 0;
        double to = 0;
        lock (_gate)
        {
            _last = snapshot;
            if (snapshot.Mode != SimulationMode.Running || _sessionId is null || snapshot.Telemetry.SimTime <= _lastSampleTime)
            {
                return;
            }

            _lastSampleTime = snapshot.Telemetry.SimTime;
            if (_window.Count == 0)
            {
                _windowStart = snapshot.Telemetry.SimTime;
            }

            _window.Add(snapshot.Telemetry);
            if (snapshot.Telemetry.SimTime - _windowStart >= SummaryIntervalSec)
            {
                toSummarise = [.. _window];
                from = _windowStart;
                to = snapshot.Telemetry.SimTime;
                _window.Clear();
            }
        }

        if (toSummarise is not null)
        {
            await WriteSummaryAsync(snapshot, toSummarise, from, to, ct).ConfigureAwait(false);
        }
    }

    // ----- session -----

    private async Task OpenSessionAsync(MachineEvent e, CancellationToken ct)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var session = new MachineSessionRecord { StartedAt = e.Timestamp };
        db.Sessions.Add(session);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        lock (_gate)
        {
            _sessionId = session.Id;
            _openFaultEventId = null;
            _window.Clear();
            _lastSampleTime = -1;
        }

        await _audit.WriteAsync("system", "SessionStarted", "Session", session.Id.ToString(), session.Id, null, ct).ConfigureAwait(false);
    }

    private async Task CloseSessionAsync(MachineSnapshot last, string reason, CancellationToken ct)
    {
        int id;
        lock (_gate)
        {
            // Callers check SessionId first, but that check and this lock are two separate steps: another path (a reset
            // event, a shutdown) may close the session in between. Closing is idempotent: whoever takes the id closes it.
            if (_sessionId is not { } openId)
            {
                return;
            }

            id = openId;
            _sessionId = null;
            _openFaultEventId = null;
            _window.Clear();
        }

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var session = await db.Sessions.FindAsync([id], ct).ConfigureAwait(false);
        if (session is null)
        {
            return;
        }

        ApplyCounters(session, last);
        session.EndedAt = last.Timestamp;
        session.EndReason = reason;
        await CloseOpenFaultsAsync(db, id, last.Timestamp, ct).ConfigureAwait(false);

        await ResolveOpenProposalsAsync(db, id, reason, ct).ConfigureAwait(false);

        // Written in the same transaction as the session close so "ended" and its audit record cannot diverge.
        db.AuditLog.Add(new AuditLogRecord
        {
            Timestamp = _time.GetUtcNow(),
            Actor = "system",
            Action = "SessionEnded",
            EntityType = "Session",
            EntityId = id.ToString(),
            SessionId = id,
            Details = reason,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// A session that is over (cleanly or not) can no longer act on its proposals: undecided ones expire and a recovery
    /// that was mid-execution is recorded as interrupted, so the operator never sees an approvable proposal for a dead
    /// session or a recovery that is "Executing" forever.
    /// </summary>
    private async Task ResolveOpenProposalsAsync(HandlerGuardDbContext db, int sessionId, string reason, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var open = await db.Proposals.Include(p => p.Executions)
            .Where(p => p.SessionId == sessionId && (p.Status == ProposalStatus.Pending || p.Status == ProposalStatus.Approved || p.Status == ProposalStatus.Executing))
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var p in open)
        {
            if (p.Status == ProposalStatus.Executing)
            {
                p.Status = ProposalStatus.Failed;
                foreach (var x in p.Executions.Where(x => x.CompletedAt == null))
                {
                    x.CompletedAt = now;
                    x.Success = false;
                    x.Result = $"Interrupted: the machine session ended ({reason}) before the recovery finished.";
                }

                p.DecisionNote ??= $"Session ended ({reason}) during execution.";
            }
            else
            {
                p.Status = ProposalStatus.Expired;
                p.DecisionNote ??= $"Session ended ({reason}) before a decision was made.";
            }
        }
    }

    private static void ApplyCounters(MachineSessionRecord s, MachineSnapshot snap)
    {
        s.SimDurationSec = snap.SimTime;
        s.Processed = snap.Counters.Processed;
        s.Passed = snap.Counters.Passed;
        s.Failed = snap.Counters.Failed;
        s.Dropped = snap.Counters.Dropped;
        s.PickFailures = snap.Counters.PickFailures;
        s.AvailabilityPct = snap.Telemetry.AvailabilityPct;
    }

    private static async Task CloseOpenFaultsAsync(HandlerGuardDbContext db, int sessionId, DateTimeOffset at, CancellationToken ct)
    {
        var faults = await db.FaultEvents.Where(f => f.SessionId == sessionId && f.ResolvedAt == null).ToListAsync(ct).ConfigureAwait(false);
        foreach (var f in faults)
        {
            f.Status = "Abandoned";
            f.ResolvedAt = at;
            f.Resolution = "Session ended before the fault was resolved.";
        }
    }

    private async Task WriteSummaryAsync(MachineSnapshot snapshot, List<TelemetrySample> samples, double from, double to, CancellationToken ct)
    {
        int? sessionId = SessionId;
        if (sessionId is null)
        {
            return;
        }

        var hold = samples.Where(s => s.VacuumStable).Select(s => s.VacuumKpa).ToList();
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.TelemetrySummaries.Add(new TelemetrySummaryRecord
        {
            SessionId = sessionId.Value,
            At = snapshot.Timestamp,
            FromSimTime = from,
            ToSimTime = to,
            State = snapshot.State.ToString(),
            SampleCount = samples.Count,
            VacuumHoldMean = hold.Count > 0 ? Math.Round(hold.Average(), 2) : null,
            VacuumHoldMin = hold.Count > 0 ? hold.Min() : null,
            MotorCurrentMean = Math.Round(samples.Average(s => s.MotorCurrentA), 3),
            MotorCurrentMax = samples.Max(s => s.MotorCurrentA),
            PositioningErrorMean = Math.Round(samples.Average(s => s.PositioningErrorUm), 2),
            PositioningErrorMax = samples.Max(s => s.PositioningErrorUm),
            TemperatureMean = Math.Round(samples.Average(s => s.TemperatureC), 2),
            VisionResponseMean = Math.Round(samples.Average(s => s.VisionResponseMs), 1),
            VisionResponseMax = samples.Max(s => s.VisionResponseMs),
            CycleTimeSec = samples[^1].CycleTimeSec,
            PickSuccessPct = samples[^1].PickSuccessRatePct,
            AvailabilityPct = samples[^1].AvailabilityPct,
        });

        var session = await db.Sessions.FindAsync([sessionId.Value], ct).ConfigureAwait(false);
        if (session is not null)
        {
            ApplyCounters(session, snapshot);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    // ----- faults -----

    private async Task OnFaultInjectedAsync(MachineEvent e, MachineSnapshot snapshot, CancellationToken ct)
    {
        if (SessionId is not { } sessionId || string.IsNullOrEmpty(e.Code))
        {
            return;
        }

        var parts = e.Code.Split(';');
        var scenario = parts[0];
        var failsOnce = parts.Contains("failsOnce");
        var component = FaultCatalog.TryParseFault(scenario, out var type) ? FaultCatalog.Get(type).AffectedComponent.ToString() : "Unknown";
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var record = new FaultEventRecord
        {
            SessionId = sessionId,
            Scenario = scenario,
            AffectedComponent = component,
            InjectedAt = e.Timestamp,
            RecoveryFailsOnce = failsOnce,
        };
        db.FaultEvents.Add(record);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        lock (_gate)
        {
            _openFaultEventId = record.Id;
        }

        await _audit.WriteAsync("operator", "FaultInjected", "FaultEvent", record.Id.ToString(), sessionId, scenario, ct).ConfigureAwait(false);
    }

    private async Task OnMachineFaultedAsync(MachineEvent e, MachineSnapshot snapshot, CancellationToken ct)
    {
        if (SessionId is not { } sessionId)
        {
            return;
        }

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var fault = OpenFaultEventId is { } id ? await db.FaultEvents.FindAsync([id], ct).ConfigureAwait(false) : null;
        if (fault is not null)
        {
            fault.FaultedAt = e.Timestamp;
            fault.Status = "Faulted";
            fault.FaultAlarmCodes = string.Join(",", snapshot.ActiveAlarms.Where(a => a.Severity == AlarmSeverity.Fault).Select(a => a.Code));
        }

        var session = await db.Sessions.FindAsync([sessionId], ct).ConfigureAwait(false);
        if (session is not null)
        {
            session.FaultCount++;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await _audit.WriteAsync("system", "MachineFaulted", "FaultEvent", fault?.Id.ToString(), sessionId, e.Message, ct).ConfigureAwait(false);
    }

    private async Task OnFaultClearedAsync(MachineEvent e, CancellationToken ct)
    {
        // Recovery clears are finalised by RecoveryCompleted (it carries the proposal id); only withdrawals end here.
        if (e.Code != "withdrawn" || SessionId is not { } sessionId || OpenFaultEventId is not { } faultId)
        {
            return;
        }

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var fault = await db.FaultEvents.FindAsync([faultId], ct).ConfigureAwait(false);
        if (fault is not null)
        {
            fault.Status = "Withdrawn";
            fault.ResolvedAt = e.Timestamp;
            fault.Resolution = "Scenario withdrawn by the operator before the machine faulted.";
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        lock (_gate)
        {
            _openFaultEventId = null;
        }

        await _audit.WriteAsync("operator", "FaultWithdrawn", "FaultEvent", faultId.ToString(), sessionId, null, ct).ConfigureAwait(false);
    }

    private async Task OnRecoveryCompletedAsync(MachineEvent e, CancellationToken ct)
    {
        if (SessionId is not { } sessionId || OpenFaultEventId is not { } faultId)
        {
            return;
        }

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var fault = await db.FaultEvents.FindAsync([faultId], ct).ConfigureAwait(false);
        if (fault is not null)
        {
            fault.Status = "Resolved";
            fault.ResolvedAt = e.Timestamp;
            fault.Resolution = $"{e.Message} (proposal {e.Code})";
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        lock (_gate)
        {
            _openFaultEventId = null;
        }

        await _audit.WriteAsync("system", "FaultResolved", "FaultEvent", faultId.ToString(), sessionId, e.Message, ct).ConfigureAwait(false);
    }

    // ----- alarms -----

    private async Task OnAlarmRaisedAsync(MachineEvent e, MachineSnapshot snapshot, CancellationToken ct)
    {
        if (SessionId is not { } sessionId)
        {
            return;
        }

        var alarm = snapshot.ActiveAlarms.FirstOrDefault(a => a.Code == e.Code);
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.Alarms.Add(new AlarmRecord
        {
            SessionId = sessionId,
            FaultEventId = OpenFaultEventId,
            EngineAlarmId = alarm?.Id ?? 0,
            Code = e.Code ?? "UNKNOWN",
            Severity = alarm?.Severity.ToString() ?? "Warning",
            Component = e.Component?.ToString() ?? string.Empty,
            Message = alarm?.Message ?? e.Message,
            RaisedAt = e.Timestamp,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task OnAlarmClearedAsync(MachineEvent e, CancellationToken ct)
    {
        if (SessionId is not { } sessionId)
        {
            return;
        }

        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var open = await db.Alarms.Where(a => a.SessionId == sessionId && a.Code == e.Code && a.ClearedAt == null).OrderByDescending(a => a.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (open is not null)
        {
            open.ClearedAt = e.Timestamp;
            open.ClearReason = e.Message.Contains('(', StringComparison.Ordinal) ? e.Message[(e.Message.LastIndexOf('(') + 1)..].TrimEnd(')', '.') : null;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }
}
