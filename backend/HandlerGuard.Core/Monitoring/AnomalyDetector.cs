using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Monitoring;

public enum IncidentSeverity
{
    Warning,
    Fault,
}

/// <summary>One observable reason to think something is wrong. Never carries the injected scenario.</summary>
public sealed record AnomalySignal(string Source, string Code, IncidentSeverity Severity, ComponentId? Component, string Detail)
{
    public string Key => $"{Source}:{Code}";

    /// <summary>The gantry and the stage it positions fail together, so they count as one place.</summary>
    public string Area => Component switch
    {
        null => "machine",
        ComponentId.GantryAxis or ComponentId.PositioningStage => "axis",
        { } c => c.ToString(),
    };
}

/// <summary>
/// Turns a machine snapshot into anomaly signals with plain rules: active alarms, the Faulted state and telemetry that
/// stays outside its limits without an alarm. No language model is involved in detection.
/// </summary>
public sealed class AnomalyDetector
{
    public const string SourceAlarm = "alarm";
    public const string SourceState = "state";
    public const string SourceTelemetry = "telemetry";
    public const string MachineFaulted = "MACHINE_FAULTED";

    // Direct sensor readings only. Cycle time and pick success describe the past (last cycle, last 20 picks) and stay
    // abnormal long after a repair, so they would reopen incidents that are over.
    private static readonly string[] WatchedMetrics =
        [DiagnosticMetrics.VacuumHold, DiagnosticMetrics.PositioningError, DiagnosticMetrics.VisionResponse, DiagnosticMetrics.MotorCurrent, DiagnosticMetrics.Temperature];

    private readonly SimulationOptions _options;
    private readonly double _sustainSec;
    private readonly Dictionary<string, double> _abnormalSince = [];

    public AnomalyDetector(SimulationOptions options, double sustainSimSeconds)
    {
        _options = options;
        _sustainSec = sustainSimSeconds;
    }

    public void Reset() => _abnormalSince.Clear();

    public IReadOnlyList<AnomalySignal> Evaluate(MachineSnapshot s)
    {
        if (s.Mode == SimulationMode.Stopped)
        {
            Reset();
            return [];
        }

        var signals = s.ActiveAlarms
            .Where(a => a.Severity != AlarmSeverity.Info)
            .Select(a => new AnomalySignal(SourceAlarm, a.Code, a.Severity == AlarmSeverity.Fault ? IncidentSeverity.Fault : IncidentSeverity.Warning, a.Component, a.Message))
            .ToList();
        if (s.State == MachineState.Faulted)
        {
            var at = s.ActiveAlarms.Where(a => a.Severity == AlarmSeverity.Fault).Select(a => (ComponentId?)a.Component).FirstOrDefault();
            signals.Add(new AnomalySignal(SourceState, MachineFaulted, IncidentSeverity.Fault, at, "The machine stopped in the Faulted state."));
        }

        foreach (var key in WatchedMetrics)
        {
            var spec = DiagnosticMetrics.All[key];
            if (spec.Select(s.Telemetry) is not { } value)
            {
                continue; // no valid reading right now (for example the gripper is empty): keep the previous verdict
            }

            var status = spec.Evaluate(value, _options);
            if (status == "Normal")
            {
                _abnormalSince.Remove(key);
                continue;
            }

            _abnormalSince.TryAdd(key, s.SimTime);
            if (s.SimTime - _abnormalSince[key] >= _sustainSec)
            {
                signals.Add(new AnomalySignal(SourceTelemetry, key, IncidentSeverity.Warning, spec.Component, $"{spec.Label} has stayed outside its limits ({status})."));
            }
        }

        return signals;
    }
}
