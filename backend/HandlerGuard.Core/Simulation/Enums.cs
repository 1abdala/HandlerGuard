namespace HandlerGuard.Core.Simulation;

/// <summary>Operating state of the handler (see docs/ARCHITECTURE.md for the transition diagram).</summary>
public enum MachineState
{
    Idle,
    Loading,
    Picking,
    Moving,
    Testing,
    Sorting,
    Faulted,
    Recovering,
}

/// <summary>Whether simulated time is advancing. Independent from <see cref="MachineState"/>.</summary>
public enum SimulationMode
{
    Stopped,
    Running,
    Paused,
}

/// <summary>Physical sub-systems that can be inspected, alarmed and highlighted in the 3D scene.</summary>
public enum ComponentId
{
    InputTray,
    PickArm,
    GantryAxis,
    PositioningStage,
    VisionCamera,
    TestSocket,
    SortGate,
    PassBin,
    FailBin,
}

public enum ComponentStatus
{
    Normal,
    Warning,
    Fault,
}

public enum AlarmSeverity
{
    Info,
    Warning,
    Fault,
}

public enum TestStatus
{
    None,
    InProgress,
    Pass,
    Fail,
}

public enum DeviceLocation
{
    Tray,
    Gripper,
    Stage,
    Socket,
    Gate,
    PassBin,
    FailBin,
    Dropped,
}

public enum DeviceStatus
{
    Queued,
    Picked,
    Inspected,
    Testing,
    Passed,
    Failed,
    Held,
    Dropped,
    Purged,
}

public enum SortGatePosition
{
    Neutral,
    Pass,
    Fail,
}

public enum EventType
{
    SimulationStarted,
    SimulationPaused,
    SimulationResumed,
    SimulationReset,
    StateChanged,
    TrayRefilled,
    CycleStarted,
    DevicePicked,
    PickFailed,
    DeviceDropped,
    DeviceInspected,
    TestCompleted,
    DeviceSorted,
    CycleCompleted,
    DevicePurged,
    FaultInjected,
    FaultCleared,
    AlarmRaised,
    AlarmCleared,
    MachineFaulted,
    RecoveryStarted,
    RecoveryCompleted,
    RecoveryFailed,
}
