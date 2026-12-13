using HandlerGuard.Core.Common;
using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Faults;

public enum FaultType
{
    VacuumLeak,
    AxisDrift,
    VisionTimeout,
}

/// <summary>Allowlisted, simulated recovery procedures. Nothing outside this enum can ever be executed.</summary>
public enum RecoveryAction
{
    ReplaceVacuumCup,
    RecalibrateAxis,
    RestartVisionSystem,
}

public sealed record RecoveryStepDef(string Name, double DurationSec);

public sealed record RecoveryActionDefinition(
    RecoveryAction Action,
    string DisplayName,
    string Description,
    string Risk,
    IReadOnlyList<string> ApplicableAlarmCodes,
    IReadOnlyList<RecoveryStepDef> Steps,
    int RepairStepIndex)
{
    public double TotalDurationSec => Steps.Sum(s => s.DurationSec);
}

/// <summary>Static description of a fault scenario, including its ground-truth expected diagnosis.</summary>
public sealed record FaultDefinition(
    FaultType Type,
    string DisplayName,
    string Description,
    ComponentId AffectedComponent,
    string ExpectedRootCause,
    RecoveryAction RecoveryAction,
    IReadOnlyList<string> ExpectedAlarmCodes,
    IReadOnlyList<string> ExpectedSymptoms);

/// <summary>Per-metric deltas a fault applies on top of baseline telemetry at a given elapsed time.</summary>
public readonly record struct FaultEffects(
    double VacuumDropKpa,
    double PositionErrorAddUm,
    double MotorCurrentAddA,
    double VisionAddMs)
{
    public static FaultEffects None => default;
}

public static class FaultCatalog
{
    public const string AlarmVacLow = "VAC_LOW";
    public const string AlarmVacLeak = "VAC_LEAK";
    public const string AlarmPickFail = "PICK_FAIL";
    public const string AlarmPickFailRepeat = "PICK_FAIL_REPEAT";
    public const string AlarmDeviceDropped = "DEVICE_DROPPED";
    public const string AlarmPosWarn = "POS_ERR_WARN";
    public const string AlarmAxisDrift = "AXIS_DRIFT";
    public const string AlarmMotorHigh = "MOTOR_CURRENT_HIGH";
    public const string AlarmTempHigh = "TEMP_HIGH";
    public const string AlarmCycleTimeHigh = "CYCLE_TIME_HIGH";
    public const string AlarmVisionSlow = "VISION_SLOW";
    public const string AlarmVisionTimeout = "VISION_TIMEOUT";
    public const string AlarmRecoveryFailed = "RECOVERY_FAILED";

    public static IReadOnlyList<FaultDefinition> Faults { get; } =
    [
        new(
            FaultType.VacuumLeak,
            "Vacuum leak",
            "A worn or cracked suction cup lets vacuum decay; picks start failing and devices may be dropped.",
            ComponentId.PickArm,
            "vacuum_leak_pick_arm",
            RecoveryAction.ReplaceVacuumCup,
            [AlarmVacLow, AlarmPickFail, AlarmVacLeak, AlarmPickFailRepeat],
            ["hold vacuum falling below baseline", "increased pick failures", "possible dropped devices"]),
        new(
            FaultType.AxisDrift,
            "Axis positioning drift",
            "Gantry axis calibration drifts: positioning deviation grows, motor works harder, settling takes longer.",
            ComponentId.PositioningStage,
            "axis_positioning_drift",
            RecoveryAction.RecalibrateAxis,
            [AlarmPosWarn, AlarmMotorHigh, AlarmTempHigh, AlarmCycleTimeHigh, AlarmAxisDrift],
            ["positioning error rising", "motor current rising", "cycle time lengthening"]),
        new(
            FaultType.VisionTimeout,
            "Vision inspection timeout",
            "The vision camera link degrades; responses slow down until an inspection request times out.",
            ComponentId.VisionCamera,
            "vision_inspection_timeout",
            RecoveryAction.RestartVisionSystem,
            [AlarmVisionSlow, AlarmVisionTimeout],
            ["vision response latency rising", "inspection timeout", "device held at stage"]),
    ];

    public static IReadOnlyList<RecoveryActionDefinition> RecoveryActions { get; } =
    [
        new(
            RecoveryAction.ReplaceVacuumCup,
            "Replace vacuum cup",
            "Isolate the vacuum line, replace the suction cup, leak-test and verify hold vacuum.",
            "Low: simulated maintenance on an idle, faulted machine.",
            [AlarmVacLeak, AlarmPickFailRepeat],
            [new("Isolate vacuum line", 1.0), new("Replace suction cup", 2.0), new("Leak test", 1.5), new("Verify hold vacuum", 1.0)],
            1),
        new(
            RecoveryAction.RecalibrateAxis,
            "Recalibrate axis",
            "Home the gantry, run encoder calibration and verify positioning accuracy.",
            "Low: simulated calibration with axes moving slowly.",
            [AlarmAxisDrift],
            [new("Home axes", 1.5), new("Run encoder calibration", 2.5), new("Verify positioning", 1.5)],
            1),
        new(
            RecoveryAction.RestartVisionSystem,
            "Restart vision system",
            "Power-cycle the camera controller, re-establish the link and run a self-test.",
            "Low: simulated camera restart; the handler is idle.",
            [AlarmVisionTimeout],
            [new("Power-cycle camera", 1.5), new("Re-establish link", 1.5), new("Self-test", 1.0)],
            0),
    ];

    public static FaultDefinition Get(FaultType type) => Faults.First(f => f.Type == type);

    public static RecoveryActionDefinition GetAction(RecoveryAction action) => RecoveryActions.First(a => a.Action == action);

    public static bool TryParseFault(string? name, out FaultType type) =>
        Enum.TryParse(name, ignoreCase: true, out type) && Enum.IsDefined(type);

    /// <summary>Evaluates the deterministic ramp of a fault <paramref name="elapsed"/> simulated seconds after injection.</summary>
    public static FaultEffects Evaluate(FaultType type, double elapsed, SimulationOptions o)
    {
        elapsed = Math.Max(0, elapsed);
        return type switch
        {
            FaultType.VacuumLeak => new FaultEffects(Math.Min(o.VacuumHoldKpa, o.LeakRateKpaPerSec * elapsed), 0, 0, 0),
            FaultType.AxisDrift => new FaultEffects(
                0,
                Math.Min(200, o.DriftRateUmPerSec * elapsed),
                Math.Min(3, o.DriftCurrentRateAPerSec * elapsed),
                0),
            FaultType.VisionTimeout => new FaultEffects(0, 0, 0, Math.Min(3000, o.VisionRateMsPerSec * elapsed)),
            _ => throw new ValidationException($"Unknown fault type {type}."),
        };
    }
}
