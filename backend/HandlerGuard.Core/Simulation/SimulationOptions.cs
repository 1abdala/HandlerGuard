namespace HandlerGuard.Core.Simulation;

/// <summary>
/// All tunable baselines, thresholds and timings of the simulated handler. Bound from the
/// <c>Simulation</c> configuration section. Lengths are millimetres, times are simulated seconds.
/// </summary>
public sealed class SimulationOptions
{
    public ulong Seed { get; set; } = 20260101;

    /// <summary>Fixed integration step. The engine always advances in multiples of this value.</summary>
    public double TickSeconds { get; set; } = 0.1;

    // ----- Machine layout (mm) -----
    public double TrayX { get; set; }

    public double StageX { get; set; } = 240;

    public double SocketX { get; set; } = 480;

    public double GateX { get; set; } = 680;

    public double BinOffsetY { get; set; } = 70;

    /// <summary>Gantry Z axis: 0 = fully raised, larger = lowered towards the table.</summary>
    public double PickZ { get; set; } = 78;

    public double PlaceZ { get; set; } = 78;

    public double GateReleaseZ { get; set; } = 65;

    public double GripperTopHeight { get; set; } = 90;

    public int TrayCapacity { get; set; } = 12;

    /// <summary>Probability that a tested device passes.</summary>
    public double PassYield { get; set; } = 0.93;

    public StepDurations Durations { get; set; } = new();

    // ----- Telemetry baselines -----
    public double VacuumHoldKpa { get; set; } = 70;

    public double VacuumNoiseKpa { get; set; } = 0.5;

    public double MotorIdleA { get; set; } = 0.85;

    public double MotorLoadA { get; set; } = 0.55;

    public double MotorNoiseA { get; set; } = 0.03;

    /// <summary>Typical (cycle-average-ish) motor current, used as a reference by CompareWithBaseline.</summary>
    public double MotorTypicalA { get; set; } = 1.1;

    public double PositioningErrorUm { get; set; } = 6;

    public double PositioningNoiseUm { get; set; } = 1.0;

    public double AmbientC { get; set; } = 30;

    public double TemperatureBaselineC { get; set; } = 40;

    public double TemperatureNoiseC { get; set; } = 0.08;

    /// <summary>Extra alignment settling time per micron of positioning error above baseline.</summary>
    public double SettleSecPerUm { get; set; } = 0.1;

    public double VisionResponseMs { get; set; } = 120;

    public double VisionNoiseMs { get; set; } = 8;

    /// <summary>Typical cycle time of an unfaulted cycle (computed from step durations, informational).</summary>
    public double CycleTimeBaselineSec { get; set; } = 11.8;

    // ----- Thresholds -----
    public double VacuumWarnKpa { get; set; } = 55;

    public double VacuumFaultKpa { get; set; } = 40;

    /// <summary>Below this hold vacuum a grip attempt always fails.</summary>
    public double PickMinKpa { get; set; } = 45;

    /// <summary>Below this hold vacuum a carried device may be dropped in transit.</summary>
    public double DropRiskKpa { get; set; } = 55;

    public int ConsecutivePickFailLimit { get; set; } = 3;

    public double PositioningWarnUm { get; set; } = 25;

    public double PositioningFaultUm { get; set; } = 50;

    public double MotorWarnA { get; set; } = 1.9;

    public double TemperatureWarnC { get; set; } = 45;

    public double VisionWarnMs { get; set; } = 400;

    public double VisionTimeoutMs { get; set; } = 1000;

    public double CycleTimeWarnSec { get; set; } = 12.5;

    public double PickSuccessWarnPct { get; set; } = 90;

    public double PickSuccessFaultPct { get; set; } = 70;

    /// <summary>A threshold must be exceeded for this long before an alarm is raised (rejects noise).</summary>
    public double DebounceSeconds { get; set; } = 0.4;

    // ----- Fault ramp parameters (per simulated second since injection) -----
    public double LeakRateKpaPerSec { get; set; } = 1.5;

    public double DriftRateUmPerSec { get; set; } = 1.2;

    public double DriftCurrentRateAPerSec { get; set; } = 0.04;

    public double VisionRateMsPerSec { get; set; } = 150;
}

/// <summary>Simulated duration of every step of the pick-and-place cycle.</summary>
public sealed class StepDurations
{
    public double TrayIndex { get; set; } = 1.6;

    public double PickDescend { get; set; } = 0.4;

    public double VacuumGrip { get; set; } = 0.5;

    public double PickAscend { get; set; } = 0.3;

    public double MoveToStage { get; set; } = 0.9;

    public double PlaceStage { get; set; } = 0.5;

    public double AlignInspectBase { get; set; } = 0.6;

    public double RegripStage { get; set; } = 0.5;

    public double MoveToSocket { get; set; } = 0.9;

    public double PlaceSocket { get; set; } = 0.5;

    public double Test { get; set; } = 2.0;

    public double PickSocket { get; set; } = 0.5;

    public double MoveToGate { get; set; } = 0.9;

    public double ReleaseGate { get; set; } = 0.5;

    public double GateSlide { get; set; } = 0.6;
}
