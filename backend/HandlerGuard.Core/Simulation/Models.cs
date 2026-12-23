namespace HandlerGuard.Core.Simulation;

/// <summary>One telemetry sample produced by the simulator on a single tick.</summary>
public sealed record TelemetrySample(
    double SimTime,
    DateTimeOffset Timestamp,
    double VacuumKpa,
    bool VacuumOn,
    bool VacuumStable,
    double MotorCurrentA,
    double AxisX,
    double AxisZ,
    double PositioningErrorUm,
    double TemperatureC,
    double VisionResponseMs,
    double CycleTimeSec,
    double PickSuccessRatePct,
    bool LastPickOk,
    TestStatus TestStatus,
    double AvailabilityPct,
    bool Available);

public sealed record AlarmInfo(
    int Id,
    string Code,
    AlarmSeverity Severity,
    ComponentId Component,
    string Message,
    double RaisedAtSimTime,
    DateTimeOffset RaisedAt,
    bool Active,
    double? ClearedAtSimTime,
    DateTimeOffset? ClearedAt,
    string? ClearReason);

public sealed record MachineEvent(
    int Id,
    double SimTime,
    DateTimeOffset Timestamp,
    EventType Type,
    string Message,
    MachineState State,
    ComponentId? Component = null,
    string? Code = null);

public sealed record DeviceSnapshot(
    string Id,
    DeviceLocation Location,
    DeviceStatus Status,
    double X,
    double Y,
    double Z);

public sealed record ArmSnapshot(double X, double Z, bool VacuumOn, string? CarryingDeviceId);

/// <summary>
/// Where every moving part was at the end of one tick. A snapshot carries all ticks since the previous one, so a viewer can follow the
/// real path at any simulation speed instead of guessing a straight line between two snapshots.
/// </summary>
public sealed record MotionFrame(
    double T,
    double ArmX,
    double ArmZ,
    bool VacuumOn,
    bool Inspecting,
    double TrayX,
    double TrayY,
    double ContactorSlide,
    double ContactorPress,
    double GateAngle,
    MovingDevice? Device);

/// <summary>The one device that is not lying in the tray, in a bin or on the deck. <c>Tilt</c> is in radians about the X axis.</summary>
public sealed record MovingDevice(string Id, DeviceLocation Location, DeviceStatus Status, double X, double Y, double Z, double Tilt);

public sealed record TraySnapshot(int TrayNumber, double OffsetX, double OffsetY, int Remaining, int Capacity);

public sealed record ComponentSnapshot(ComponentId Id, ComponentStatus Status, string? Detail);

public sealed record CounterSnapshot(int Processed, int Passed, int Failed, int Dropped, int PickFailures, int Purged);

public sealed record RecoverySnapshot(
    string Action,
    string StepName,
    int StepIndex,
    int StepCount,
    double Progress,
    int Attempt);

/// <summary>Everything the UI needs to render one frame of the digital twin. Authoritative.</summary>
public sealed record MachineSnapshot(
    long Sequence,
    int SessionNumber,
    SimulationMode Mode,
    MachineState State,
    string Step,
    string StepId,
    double SimTime,
    DateTimeOffset Timestamp,
    double SpeedMultiplier,
    TelemetrySample Telemetry,
    ArmSnapshot Arm,
    TraySnapshot Tray,
    SortGatePosition SortGate,
    bool ContactorEngaged,
    IReadOnlyList<ComponentSnapshot> Components,
    IReadOnlyList<DeviceSnapshot> Devices,
    IReadOnlyList<AlarmInfo> ActiveAlarms,
    CounterSnapshot Counters,
    RecoverySnapshot? Recovery,
    ActiveFaultInfo? InjectedFault,
    IReadOnlyList<MotionFrame> Motion);

/// <summary>Operator-visible description of the fault scenario currently injected on the test bench.</summary>
public sealed record ActiveFaultInfo(string Type, double InjectedAtSimTime, bool RecoveryFailsOnce);
