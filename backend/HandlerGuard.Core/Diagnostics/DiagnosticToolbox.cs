using System.Diagnostics;
using System.Globalization;
using HandlerGuard.Core.Common;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Recovery;
using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Diagnostics;

public sealed record ToolCallRecord(
    int Index,
    string Name,
    string Arguments,
    string Summary,
    bool Success,
    string? Error,
    double DurationMs,
    DateTimeOffset At,
    object? Result);

/// <summary>
/// The eight read-only diagnostic tools. This class (and everything the LLM can reach) only depends on
/// <see cref="IDiagnosticDataSource"/> and <see cref="IRecoveryProposer"/>: it has no reference to the machine
/// controller, so it cannot change machine state. <c>ProposeRecovery</c> can only create a *pending* proposal.
/// </summary>
public sealed class DiagnosticToolbox
{
    private const int MaxPoints = 15;

    /// <summary>Upper bound on recorded tool calls per toolbox (one investigation). A looping or abusive model cannot flood the timeline, the database or the event stream.</summary>
    public const int MaxToolCalls = 80;

    // Set while the toolbox re-runs its own analysis to check a proposal: those internal reads are not tool calls the
    // agent made and must not appear in the visible timeline. Thread-static because the check is synchronous.
    [ThreadStatic]
    private static bool _silent;

    private readonly IDiagnosticDataSource _data;
    private readonly IRecoveryProposer? _proposer;
    private readonly TimeProvider _time;
    private readonly List<ToolCallRecord> _calls = [];
    private readonly object _lock = new();

    public DiagnosticToolbox(IDiagnosticDataSource data, IRecoveryProposer? proposer = null, TimeProvider? time = null)
    {
        _data = data;
        _proposer = proposer;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised after every tool call (success or failure). Used for the progress timeline.</summary>
    public event Action<ToolCallRecord>? ToolCompleted;

    public string ProposedBy { get; set; } = "diagnostic-agent";

    /// <summary>Id of the persisted report a proposal made through this toolbox should be linked to.</summary>
    public string? ReportId { get; set; }

    /// <summary>
    /// When false, <see cref="ProposeRecoveryAsync"/> is refused. The agent closes proposals while an LLM is writing its
    /// explanation: the application creates the one proposal itself, linked to the saved report, afterwards.
    /// </summary>
    public bool ProposalsEnabled { get; set; } = true;

    public IReadOnlyList<ToolCallRecord> Calls
    {
        get
        {
            lock (_lock)
            {
                return [.. _calls];
            }
        }
    }

    // ----- 1. GetMachineState -----

    public MachineStateResult GetMachineState() =>
        Run("GetMachineState", "{}", () =>
        {
            var state = _data.GetState();
            var events = _data.GetEvents();
            var held = state.Devices.Where(d => d.Status == DeviceStatus.Held).Select(d => $"{d.Id}@{d.Location}").ToList();
            return new MachineStateResult(
                state.State.ToString(),
                state.Mode.ToString(),
                state.Step,
                state.SimTime,
                state.Timestamp,
                state.SessionNumber,
                state.ActiveAlarms.Count,
                state.State is MachineState.Faulted or MachineState.Recovering,
                Anchor(state, events),
                [.. state.Components.Select(c => new ComponentStatusInfo(c.Id.ToString(), c.Status.ToString(), c.Detail))],
                state.Counters,
                state.Recovery?.StepName,
                held);
        }, r => $"{r.State} ({r.Mode}), {r.ActiveAlarmCount} active alarm(s), step '{r.Step}'");

    // ----- 2. QueryTelemetry -----

    public TelemetryQueryResult QueryTelemetry(string metric, double windowSeconds = 30) =>
        Run("QueryTelemetry", Args(("metric", metric), ("windowSeconds", windowSeconds)), () => QueryCore(DiagnosticMetrics.Resolve(metric), windowSeconds),
            r => r.SampleCount == 0
                ? $"{r.Metric}: no samples in the last {r.WindowSec:0} s"
                : $"{r.Metric}: n={r.SampleCount}, mean {Fmt(r.Mean)} {r.Unit}, recent {Fmt(r.RecentMean)}, slope {Fmt(r.SlopePerSec, 3)} {r.Unit}/s");

    // ----- 3. GetAlarmHistory -----

    public AlarmHistoryResult GetAlarmHistory(int limit = 20, bool activeOnly = false) =>
        Run("GetAlarmHistory", Args(("limit", limit), ("activeOnly", activeOnly)), () =>
        {
            var all = _data.GetAlarms();
            var filtered = (activeOnly ? all.Where(a => a.Active) : all).OrderByDescending(a => a.RaisedAtSimTime).Take(Math.Clamp(limit, 1, 100)).Select(ToView).ToList();
            return new AlarmHistoryResult(all.Count, all.Count(a => a.Active), filtered);
        }, r => $"{r.Alarms.Count} alarm(s) returned ({r.ActiveCount} active of {r.Total})");

    // ----- 4. CompareWithBaseline -----

    public BaselineComparison CompareWithBaseline(string metric, double windowSeconds = 20) =>
        Run("CompareWithBaseline", Args(("metric", metric), ("windowSeconds", windowSeconds)), () => CompareCore(DiagnosticMetrics.Resolve(metric), windowSeconds),
            r => r.Summary);

    // ----- 5. InspectComponent -----

    public ComponentInspection InspectComponent(string component) =>
        Run("InspectComponent", Args(("component", component)), () => InspectCore(ParseComponent(component)),
            r => $"{r.Component}: {r.Status}, {r.ActiveAlarms.Count} active alarm(s), {r.Facts.Count} fact(s)");

    // ----- 6. GetFaultHistory -----

    public FaultHistoryResult GetFaultHistory(int limit = 10) =>
        Run("GetFaultHistory", Args(("limit", limit)), () =>
        {
            var state = _data.GetState();
            var entries = new List<FaultHistoryEntry>();
            foreach (var e in _data.GetEvents().Where(e => e.Type is EventType.MachineFaulted or EventType.RecoveryCompleted or EventType.RecoveryFailed))
            {
                entries.Add(new FaultHistoryEntry(e.Timestamp, state.SessionNumber, e.Type.ToString(), e.Component?.ToString(), e.Code, e.Message, null));
            }

            foreach (var a in _data.GetAlarms().Where(a => a.Severity == AlarmSeverity.Fault))
            {
                entries.Add(new FaultHistoryEntry(a.RaisedAt, state.SessionNumber, "FaultAlarm", a.Component.ToString(), a.Code, a.Message, a.Active ? null : a.ClearReason));
            }

            entries.AddRange(_data.GetPriorFaults(limit));
            var ordered = entries.OrderByDescending(e => e.At).Take(Math.Clamp(limit, 1, 50)).ToList();
            return new FaultHistoryResult(ordered.Count, ordered);
        }, r => $"{r.Count} fault history entr{(r.Count == 1 ? "y" : "ies")}");

    // ----- 7. GenerateDiagnosticReport -----

    /// <summary>Runs the full deterministic investigation (calling the other tools) and returns the structured report.</summary>
    public DiagnosticReport GenerateDiagnosticReport() =>
        Run("GenerateDiagnosticReport", "{}", () =>
        {
            var evidence = CollectEvidence();
            return DiagnosticRuleEngine.Analyze(evidence, _data.Options, _time.GetUtcNow());
        }, r => $"{r.Verdict}: {r.DetectedIssue} (confidence {r.Confidence:0.00})");

    // ----- 8. ProposeRecovery -----

    /// <summary>Creates a pending recovery proposal for operator review. It never executes anything.</summary>
    public async Task<RecoveryProposalResult> ProposeRecoveryAsync(string action, string reason, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var args = Args(("action", action), ("reason", reason));
        try
        {
            EnforceBudget("ProposeRecovery");
            if (!RecoveryPolicy.TryParseAction(action, out var parsed))
            {
                throw new ValidationException($"'{action}' is not an allowlisted recovery action. Allowed: {string.Join(", ", RecoveryPolicy.Allowlist.Select(a => a.Action))}.", "action_not_allowed");
            }

            if (_proposer is null)
            {
                throw new ConflictException("Recovery proposals are not available in this context.", "proposer_unavailable");
            }

            if (!ProposalsEnabled)
            {
                throw new ConflictException("Proposals are closed while the explanation is being written; the application creates the proposal from the saved report.", "proposals_closed");
            }

            // The deterministic diagnosis, not the caller, decides what may be proposed and why. The caller's reason is
            // kept in the tool-call log only: it is never shown to the operator as the justification for a recovery.
            var authoritative = CurrentRecommendation();
            if (authoritative.Verdict != DiagnosticVerdict.FaultIdentified || authoritative.RecommendedRecovery != parsed)
            {
                var recommended = authoritative.Verdict == DiagnosticVerdict.FaultIdentified && authoritative.RecommendedRecovery is { } r ? FaultCatalog.GetAction(r).DisplayName : "none";
                throw new ConflictException($"The deterministic diagnosis ({authoritative.Verdict}) does not recommend '{FaultCatalog.GetAction(parsed).DisplayName}'; recommended action: {recommended}. Only the recommended action can be proposed.", "not_recommended");
            }

            var canonicalReason = $"{authoritative.SuspectedRootCause} Confidence {authoritative.Confidence.ToString("0.00", CultureInfo.InvariantCulture)}.";
            var result = await _proposer.ProposeAsync(new ProposeRecoveryRequest(parsed, canonicalReason, ProposedBy, ReportId), ct).ConfigureAwait(false);
            Record("ProposeRecovery", args, $"{(result.Created ? "pending proposal created" : "not created")}: {result.Message}", true, null, sw, result);
            return result;
        }
        catch (Exception ex) when (ex is DomainException or InvalidOperationException)
        {
            Record("ProposeRecovery", args, ex.Message, false, ex.Message, sw, null);
            throw;
        }
    }

    private DiagnosticReport CurrentRecommendation()
    {
        var wasSilent = _silent;
        _silent = true;
        try
        {
            return DiagnosticRuleEngine.Analyze(CollectEvidence(), _data.Options, _time.GetUtcNow());
        }
        finally
        {
            _silent = wasSilent;
        }
    }

    // ----- Evidence collection (used by GenerateDiagnosticReport and the agent) -----

    public EvidenceBundle CollectEvidence()
    {
        var state = GetMachineState();
        var alarms = GetAlarmHistory(30);
        var telemetry = new Dictionary<string, TelemetryQueryResult>();
        var comparisons = new Dictionary<string, BaselineComparison>();
        foreach (var key in DiagnosticMetrics.All.Keys)
        {
            telemetry[key] = QueryTelemetry(key, 30);
            comparisons[key] = CompareWithBaseline(key, 20);
        }

        // Inspect the components that look suspicious: those with alarms first, then those with off-baseline metrics.
        var candidates = new List<ComponentId>();
        foreach (var a in alarms.Alarms.Where(a => a.Active))
        {
            AddCandidate(candidates, Enum.Parse<ComponentId>(a.Component));
        }

        foreach (var (key, comparison) in comparisons)
        {
            if (comparison.Status is "Warning" or "Fault")
            {
                AddCandidate(candidates, DiagnosticMetrics.All[key].Component);
            }
        }

        var inspections = candidates.Take(3).Select(c => InspectComponent(c.ToString())).ToList();
        var history = GetFaultHistory(10);
        return new EvidenceBundle(state, telemetry, comparisons, alarms, inspections, history);
    }

    private static void AddCandidate(List<ComponentId> list, ComponentId id)
    {
        if (!list.Contains(id))
        {
            list.Add(id);
        }
    }

    // ----- Implementation helpers -----

    private static double Anchor(DiagnosticState state, IReadOnlyList<MachineEvent> events)
    {
        if (state.State is MachineState.Faulted or MachineState.Recovering)
        {
            var e = events.LastOrDefault(x => x.Type is EventType.MachineFaulted or EventType.RecoveryFailed);
            if (e is not null)
            {
                return e.SimTime;
            }
        }

        return state.SimTime;
    }

    private TelemetryQueryResult QueryCore(MetricSpec spec, double windowSeconds)
    {
        var window = Math.Clamp(windowSeconds, 5, 300);
        var state = _data.GetState();
        var anchor = Anchor(state, _data.GetEvents());
        var points = _data.GetTelemetry()
            .Where(s => s.SimTime > anchor - window && s.SimTime <= anchor + 1e-6)
            .Select(s => (s.SimTime, Value: spec.Select(s)))
            .Where(p => p.Value.HasValue)
            .Select(p => new TelemetryPoint(p.SimTime, p.Value!.Value))
            .ToList();

        if (points.Count == 0)
        {
            return new TelemetryQueryResult(spec.Key, spec.Unit, window, anchor, 0, null, null, null, null, null, null, null, [], $"No samples in the last {window:0} s. {spec.Note}".Trim());
        }

        var values = points.Select(p => p.Value).ToList();
        var recent = values.TakeLast(Math.Min(5, values.Count)).Average();
        var slope = points.Count >= 3 ? Slope(points) : (double?)null;
        var note = points.Count < 5 ? "Only a few samples: the trend is unreliable." : spec.Note;
        return new TelemetryQueryResult(
            spec.Key,
            spec.Unit,
            window,
            anchor,
            points.Count,
            Round(values.Min()),
            Round(values.Max()),
            Round(values.Average()),
            Round(values[0]),
            Round(values[^1]),
            Round(recent),
            slope is null ? null : Math.Round(slope.Value, 4),
            Downsample(points),
            note);
    }

    private BaselineComparison CompareCore(MetricSpec spec, double windowSeconds)
    {
        var q = QueryCore(spec, windowSeconds);
        var o = _data.Options;
        var baseline = spec.Baseline(o);
        var warn = spec.Warn(o);
        var fault = spec.Fault(o);
        var direction = spec.Direction.ToString();
        if (q.RecentMean is not { } recent)
        {
            return new BaselineComparison(spec.Key, spec.Unit, baseline, warn, fault, direction, q.WindowSec, 0, null, null, null, null, null, "NoData", $"{spec.Label}: no data in the last {q.WindowSec:0} s.");
        }

        var dev = recent - baseline;
        var pct = baseline == 0 ? (double?)null : Math.Round(100 * dev / baseline, 1);
        var status = spec.Evaluate(recent, o);
        var trend = q.SlopePerSec is { } s ? $"; trend {s:+0.###;-0.###;0} {spec.Unit}/s over {q.WindowSec:0} s" : string.Empty;
        var limits = (warn, fault) switch
        {
            ({ } w, { } f) => $" (warning {Op(spec)} {w:0.##}, fault {Op(spec)} {f:0.##})",
            ({ } w, null) => $" (warning {Op(spec)} {w:0.##})",
            _ => string.Empty,
        };
        var summary = $"{spec.Label}: recent {recent:0.##} {spec.Unit} vs baseline {baseline:0.##} {spec.Unit} ({(pct is null ? "n/a" : $"{pct:+0.#;-0.#;0}%")}){limits} → {status}{trend}.";
        return new BaselineComparison(spec.Key, spec.Unit, baseline, warn, fault, direction, q.WindowSec, q.SampleCount, q.Mean, q.RecentMean, Round(dev), pct, q.SlopePerSec, status, summary);
    }

    private ComponentInspection InspectCore(ComponentId id)
    {
        var state = _data.GetState();
        var events = _data.GetEvents();
        var anchor = Anchor(state, events);
        var comp = state.Components.First(c => c.Id == id);
        var alarms = state.ActiveAlarms.Where(a => a.Component == id).Select(ToView).ToList();
        var related = DiagnosticMetrics.All.Values.Where(m => m.Component == id).Select(m => CompareCore(m, 20)).ToList();
        var recentEvents = events
            .Where(e => e.SimTime > anchor - 60 && e.SimTime <= anchor + 1e-6 && e.Component == id)
            .TakeLast(8)
            .Select(e => new EventView(e.SimTime, e.Timestamp, e.Type.ToString(), e.Message, e.Component?.ToString(), e.Code))
            .ToList();

        var facts = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var windowEvents = events.Where(e => e.SimTime > anchor - 60 && e.SimTime <= anchor + 1e-6).ToList();
        switch (id)
        {
            case ComponentId.PickArm:
                facts["pickFailuresLast60s"] = windowEvents.Count(e => e.Type == EventType.PickFailed).ToString(CultureInfo.InvariantCulture);
                facts["devicesDroppedLast60s"] = windowEvents.Count(e => e.Type == EventType.DeviceDropped).ToString(CultureInfo.InvariantCulture);
                facts["totalPickFailures"] = state.Counters.PickFailures.ToString(CultureInfo.InvariantCulture);
                facts["totalDropped"] = state.Counters.Dropped.ToString(CultureInfo.InvariantCulture);
                facts["vacuumCommandedOn"] = state.Telemetry.VacuumOn.ToString();
                break;
            case ComponentId.PositioningStage:
            case ComponentId.GantryAxis:
                facts["axisX_mm"] = state.Telemetry.AxisX.ToString("0.#", CultureInfo.InvariantCulture);
                facts["axisZ_mm"] = state.Telemetry.AxisZ.ToString("0.#", CultureInfo.InvariantCulture);
                facts["lastCycleTime_s"] = state.Telemetry.CycleTimeSec.ToString("0.##", CultureInfo.InvariantCulture);
                break;
            case ComponentId.VisionCamera:
                var heldAtStage = state.Devices.Where(d => d.Status == DeviceStatus.Held && d.Location == DeviceLocation.Stage).Select(d => d.Id).ToList();
                facts["deviceHeldAtStage"] = heldAtStage.Count > 0 ? string.Join(",", heldAtStage) : "none";
                facts["haltedDuringInspection"] = (state.State == MachineState.Faulted && state.StepId == nameof(StepId.AlignInspect)).ToString();
                facts["currentResponse_ms"] = state.Telemetry.VisionResponseMs.ToString("0", CultureInfo.InvariantCulture);
                break;
            case ComponentId.TestSocket:
                facts["testStatus"] = state.Telemetry.TestStatus.ToString();
                break;
            case ComponentId.InputTray:
                break;
            case ComponentId.SortGate:
            case ComponentId.PassBin:
            case ComponentId.FailBin:
                facts["processed"] = state.Counters.Processed.ToString(CultureInfo.InvariantCulture);
                break;
        }

        return new ComponentInspection(id.ToString(), comp.Status.ToString(), comp.Detail, alarms, related, recentEvents, facts);
    }

    private static ComponentId ParseComponent(string? name)
    {
        if (name is not null && Enum.TryParse<ComponentId>(name.Trim(), true, out var id) && Enum.IsDefined(id))
        {
            return id;
        }

        throw new ValidationException($"Unknown component '{name}'. Valid components: {string.Join(", ", Enum.GetNames<ComponentId>())}.", "unknown_component");
    }

    private static AlarmView ToView(AlarmInfo a) =>
        new(a.Id, a.Code, a.Severity.ToString(), a.Component.ToString(), a.Message, a.RaisedAtSimTime, a.RaisedAt, a.Active, a.ClearedAtSimTime);

    private static double? Slope(IReadOnlyList<TelemetryPoint> points)
    {
        var n = points.Count;
        var mx = points.Average(p => p.SimTime);
        var my = points.Average(p => p.Value);
        var sxx = points.Sum(p => (p.SimTime - mx) * (p.SimTime - mx));
        if (sxx < 1e-9)
        {
            return null;
        }

        return points.Sum(p => (p.SimTime - mx) * (p.Value - my)) / sxx;
    }

    private static List<TelemetryPoint> Downsample(List<TelemetryPoint> points)
    {
        if (points.Count <= MaxPoints)
        {
            return points.Select(p => new TelemetryPoint(Math.Round(p.SimTime, 1), Math.Round(p.Value, 2))).ToList();
        }

        var result = new List<TelemetryPoint>();
        for (var i = 0; i < MaxPoints; i++)
        {
            var p = points[(int)Math.Round(i * (points.Count - 1) / (double)(MaxPoints - 1))];
            result.Add(new TelemetryPoint(Math.Round(p.SimTime, 1), Math.Round(p.Value, 2)));
        }

        return result;
    }

    private static double Round(double v) => Math.Round(v, 3);

    private static string Fmt(double? v, int digits = 2) => v is null ? "n/a" : v.Value.ToString("F" + digits, CultureInfo.InvariantCulture);

    private static string Op(MetricSpec spec) => spec.Direction == MetricDirection.HigherIsWorse ? ">" : "<";

    private static string Args(params (string Name, object? Value)[] args) =>
        "{" + string.Join(", ", args.Select(a => $"\"{a.Name}\": {(a.Value is string s ? $"\"{s}\"" : Convert.ToString(a.Value, CultureInfo.InvariantCulture)?.ToLowerInvariant())}")) + "}";

    private T Run<T>(string name, string args, Func<T> body, Func<T, string> summarize)
    {
        EnforceBudget(name);
        var sw = Stopwatch.StartNew();
        try
        {
            var result = body();
            Record(name, args, summarize(result), true, null, sw, result);
            return result;
        }
        catch (Exception ex) when (ex is DomainException)
        {
            Record(name, args, ex.Message, false, ex.Message, sw, null);
            throw;
        }
    }

    private void EnforceBudget(string name)
    {
        int count;
        lock (_lock)
        {
            count = _calls.Count;
        }

        if (!_silent && count >= MaxToolCalls)
        {
            throw new ConflictException($"Tool budget of {MaxToolCalls} calls per investigation is used up; '{name}' was not run.", "tool_budget_exceeded");
        }
    }

    private void Record(string name, string args, string summary, bool ok, string? error, Stopwatch sw, object? result)
    {
        if (_silent)
        {
            return;
        }

        ToolCallRecord record;
        lock (_lock)
        {
            record = new ToolCallRecord(_calls.Count + 1, name, args, summary, ok, error, Math.Round(sw.Elapsed.TotalMilliseconds, 2), _time.GetUtcNow(), result);
            _calls.Add(record);
        }

        ToolCompleted?.Invoke(record);
    }
}

public sealed record EvidenceBundle(
    MachineStateResult State,
    IReadOnlyDictionary<string, TelemetryQueryResult> Telemetry,
    IReadOnlyDictionary<string, BaselineComparison> Comparisons,
    AlarmHistoryResult Alarms,
    IReadOnlyList<ComponentInspection> Inspections,
    FaultHistoryResult FaultHistory);
