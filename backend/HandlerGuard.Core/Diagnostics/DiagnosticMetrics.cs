using HandlerGuard.Core.Common;
using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Diagnostics;

public enum MetricDirection
{
    HigherIsWorse,
    LowerIsWorse,
}

/// <summary>Describes a telemetry metric the diagnostic tools can query: how to read it and what is normal.</summary>
public sealed record MetricSpec(
    string Key,
    string Label,
    string Unit,
    ComponentId Component,
    MetricDirection Direction,
    Func<SimulationOptions, double> Baseline,
    Func<SimulationOptions, double?> Warn,
    Func<SimulationOptions, double?> Fault,
    Func<TelemetrySample, double?> Select,
    string? Note = null)
{
    public string Evaluate(double value, SimulationOptions o)
    {
        var warn = Warn(o);
        var fault = Fault(o);
        if (Direction == MetricDirection.HigherIsWorse)
        {
            if (fault is { } f && value > f)
            {
                return "Fault";
            }

            return warn is { } w && value > w ? "Warning" : "Normal";
        }

        if (fault is { } lf && value < lf)
        {
            return "Fault";
        }

        return warn is { } lw && value < lw ? "Warning" : "Normal";
    }
}

public static class DiagnosticMetrics
{
    public const string VacuumHold = "vacuum_hold_kpa";
    public const string MotorCurrent = "motor_current_a";
    public const string PositioningError = "positioning_error_um";
    public const string Temperature = "temperature_c";
    public const string VisionResponse = "vision_response_ms";
    public const string CycleTime = "cycle_time_sec";
    public const string PickSuccess = "pick_success_pct";

    public static IReadOnlyDictionary<string, MetricSpec> All { get; } = new[]
    {
        new MetricSpec(VacuumHold, "Hold vacuum", "kPa", ComponentId.PickArm, MetricDirection.LowerIsWorse, o => o.VacuumHoldKpa, o => o.VacuumWarnKpa, o => o.VacuumFaultKpa, s => s.VacuumStable ? s.VacuumKpa : null, "Only samples where the gripper holds a stable vacuum are used."),
        new MetricSpec(MotorCurrent, "Gantry motor current", "A", ComponentId.GantryAxis, MetricDirection.HigherIsWorse, o => o.MotorTypicalA, o => o.MotorWarnA, _ => null, s => s.MotorCurrentA),
        new MetricSpec(PositioningError, "Positioning error", "µm", ComponentId.PositioningStage, MetricDirection.HigherIsWorse, o => o.PositioningErrorUm, o => o.PositioningWarnUm, o => o.PositioningFaultUm, s => s.PositioningErrorUm),
        new MetricSpec(Temperature, "Axis temperature", "°C", ComponentId.GantryAxis, MetricDirection.HigherIsWorse, o => o.TemperatureBaselineC, o => o.TemperatureWarnC, _ => null, s => s.TemperatureC),
        new MetricSpec(VisionResponse, "Vision response time", "ms", ComponentId.VisionCamera, MetricDirection.HigherIsWorse, o => o.VisionResponseMs, o => o.VisionWarnMs, o => o.VisionTimeoutMs, s => s.VisionResponseMs),
        new MetricSpec(CycleTime, "Cycle time", "s", ComponentId.GantryAxis, MetricDirection.HigherIsWorse, o => o.CycleTimeBaselineSec, o => o.CycleTimeWarnSec, _ => null, s => s.CycleTimeSec > 0 ? s.CycleTimeSec : null, "Last completed cycle; updates once per device."),
        new MetricSpec(PickSuccess, "Pick success rate", "%", ComponentId.PickArm, MetricDirection.LowerIsWorse, _ => 100, o => o.PickSuccessWarnPct, o => o.PickSuccessFaultPct, s => s.PickSuccessRatePct, "Rolling over the last 20 grip attempts."),
    }.ToDictionary(m => m.Key);

    public static MetricSpec Resolve(string? key)
    {
        if (key is not null && All.TryGetValue(key.Trim().ToLowerInvariant(), out var spec))
        {
            return spec;
        }

        throw new ValidationException($"Unknown metric '{key}'. Valid metrics: {string.Join(", ", All.Keys)}.", "unknown_metric");
    }
}
