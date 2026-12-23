using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Monitoring;

public enum IncidentChangeKind
{
    Opened,
    Updated,
    Escalated,
    Closed,
}

public sealed record SignalSummary(string Source, string Code, IncidentSeverity Severity, string? Component, string Detail, int Count);

public sealed record IncidentChange(IncidentChangeKind Kind, IncidentSeverity Severity, IReadOnlyList<SignalSummary> Signals, string? Reason = null);

public sealed record IncidentTrackerSettings(double ConfirmSimSeconds, double ClearSimSeconds, TimeSpan Cooldown);

/// <summary>
/// Decides when anomalies become one incident: a warning must last a moment, repeated alarms and a warning that turns into
/// a fault join the open incident, and warnings from the same place are ignored for a while after it closes. A stopped
/// machine always opens an incident. Not thread-safe: one reader feeds it.
/// </summary>
public sealed class IncidentTracker
{
    private readonly AnomalyDetector _detector;
    private readonly IncidentTrackerSettings _settings;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, SignalSummary> _signals = [];
    private readonly HashSet<string> _areas = [];
    private readonly HashSet<string> _activeKeys = [];
    private IncidentSeverity? _open;
    private double? _confirmSince;
    private double? _quietSince;
    private DateTimeOffset? _closedAt;

    public IncidentTracker(AnomalyDetector detector, IncidentTrackerSettings settings, TimeProvider time)
    {
        _detector = detector;
        _settings = settings;
        _time = time;
    }

    public bool IsOpen => _open is not null;

    public IncidentChange? Observe(MachineSnapshot s)
    {
        var signals = _detector.Evaluate(s);
        return _open is null ? ObserveIdle(s, signals) : ObserveOpen(s, signals);
    }

    /// <summary>The approved recovery repaired the machine.</summary>
    public IncidentChange? Recovered() => Close("Recovery completed");

    /// <summary>The simulation was reset: whatever comes next belongs to a new session.</summary>
    public IncidentChange? SimulationReset()
    {
        var change = Close("Simulation reset");
        _detector.Reset();
        _closedAt = null;
        _areas.Clear();
        _confirmSince = null;
        return change;
    }

    private IncidentChange? ObserveIdle(MachineSnapshot s, IReadOnlyList<AnomalySignal> signals)
    {
        var relevant = InCooldown
            ? signals.Where(x => x.Source == AnomalyDetector.SourceState || !_areas.Contains(x.Area)).ToList()
            : signals;
        if (relevant.Count == 0)
        {
            _confirmSince = null;
            return null;
        }

        var severity = relevant.Max(x => x.Severity);
        _confirmSince ??= s.SimTime;
        if (severity == IncidentSeverity.Warning && s.SimTime - _confirmSince < _settings.ConfirmSimSeconds)
        {
            return null;
        }

        _open = severity;
        _confirmSince = null;
        _quietSince = null;
        _signals.Clear();
        _areas.Clear();
        _activeKeys.Clear();
        Merge(signals);
        return new IncidentChange(IncidentChangeKind.Opened, severity, Summary());
    }

    private IncidentChange? ObserveOpen(MachineSnapshot s, IReadOnlyList<AnomalySignal> signals)
    {
        var added = Merge(signals);
        if (signals.Count == 0 && s.State is not (MachineState.Faulted or MachineState.Recovering))
        {
            _quietSince ??= s.SimTime;
            return s.SimTime - _quietSince >= _settings.ClearSimSeconds ? Close("Cleared without a recovery") : null;
        }

        _quietSince = null;
        if (_open == IncidentSeverity.Warning && signals.Any(x => x.Severity == IncidentSeverity.Fault))
        {
            _open = IncidentSeverity.Fault;
            return new IncidentChange(IncidentChangeKind.Escalated, IncidentSeverity.Fault, Summary());
        }

        return added ? new IncidentChange(IncidentChangeKind.Updated, _open!.Value, Summary()) : null;
    }

    private bool InCooldown => _closedAt is { } at && _time.GetUtcNow() - at < _settings.Cooldown;

    private bool Merge(IReadOnlyList<AnomalySignal> signals)
    {
        var added = false;
        foreach (var x in signals)
        {
            _areas.Add(x.Area);
            if (_activeKeys.Contains(x.Key))
            {
                continue;
            }

            // Counted once per onset: an alarm that clears and comes back is a repeat, one that stays on is not.
            var count = _signals.TryGetValue(x.Key, out var known) ? known.Count + 1 : 1;
            _signals[x.Key] = new SignalSummary(x.Source, x.Code, x.Severity, x.Component?.ToString(), x.Detail, count);
            added = true;
        }

        _activeKeys.Clear();
        _activeKeys.UnionWith(signals.Select(x => x.Key));
        return added;
    }

    private IncidentChange? Close(string reason)
    {
        if (_open is not { } severity)
        {
            return null;
        }

        _open = null;
        _quietSince = null;
        _confirmSince = null;
        _closedAt = _time.GetUtcNow();
        return new IncidentChange(IncidentChangeKind.Closed, severity, Summary(), reason);
    }

    private List<SignalSummary> Summary() => [.. _signals.Values.OrderByDescending(x => x.Severity).ThenBy(x => x.Code, StringComparer.Ordinal)];
}
