namespace HandlerGuard.Core.Simulation;

/// <summary>Steps of one pick-and-place cycle, in execution order.</summary>
public enum StepId
{
    TrayIndex,
    PickDescend,
    VacuumGrip,
    PickAscend,
    MoveToStage,
    PlaceStage,
    AlignInspect,
    RegripStage,
    MoveToSocket,
    PlaceSocket,
    Test,
    PickSocket,
    MoveToGate,
    ReleaseGate,
    GateSlide,
}

/// <summary>Declarative description of the cycle: which machine state each step belongs to and where the arm goes.</summary>
public sealed record StepDef(StepId Id, MachineState State, string Label, double ToX, double ToZ);

public static class CycleProgram
{
    public static IReadOnlyList<StepDef> Build(SimulationOptions o) =>
    [
        new(StepId.TrayIndex, MachineState.Loading, "Indexing tray", o.TrayX, 0),
        new(StepId.PickDescend, MachineState.Picking, "Descending to pick", o.TrayX, o.PickZ),
        new(StepId.VacuumGrip, MachineState.Picking, "Building vacuum", o.TrayX, o.PickZ),
        new(StepId.PickAscend, MachineState.Picking, "Lifting device", o.TrayX, 0),
        new(StepId.MoveToStage, MachineState.Moving, "Moving to positioning stage", o.StageX, 0),
        new(StepId.PlaceStage, MachineState.Moving, "Placing on stage", o.StageX, o.PlaceZ),
        new(StepId.AlignInspect, MachineState.Moving, "Aligning and inspecting", o.StageX, 0),
        new(StepId.RegripStage, MachineState.Moving, "Re-gripping from stage", o.StageX, o.PlaceZ),
        new(StepId.MoveToSocket, MachineState.Moving, "Moving to test socket", o.SocketX, 0),
        new(StepId.PlaceSocket, MachineState.Moving, "Seating device in socket", o.SocketX, o.PlaceZ),
        new(StepId.Test, MachineState.Testing, "Electrical test", o.SocketX, 0),
        new(StepId.PickSocket, MachineState.Sorting, "Picking tested device", o.SocketX, o.PlaceZ),
        new(StepId.MoveToGate, MachineState.Sorting, "Moving to sort gate", o.GateX, 0),
        new(StepId.ReleaseGate, MachineState.Sorting, "Releasing onto sort gate", o.GateX, o.GateReleaseZ),
        new(StepId.GateSlide, MachineState.Sorting, "Sorting into bin", o.GateX, 0),
    ];

    public static double BaseDuration(StepId id, StepDurations d) => id switch
    {
        StepId.TrayIndex => d.TrayIndex,
        StepId.PickDescend => d.PickDescend,
        StepId.VacuumGrip => d.VacuumGrip,
        StepId.PickAscend => d.PickAscend,
        StepId.MoveToStage => d.MoveToStage,
        StepId.PlaceStage => d.PlaceStage,
        StepId.AlignInspect => d.AlignInspectBase,
        StepId.RegripStage => d.RegripStage,
        StepId.MoveToSocket => d.MoveToSocket,
        StepId.PlaceSocket => d.PlaceSocket,
        StepId.Test => d.Test,
        StepId.PickSocket => d.PickSocket,
        StepId.MoveToGate => d.MoveToGate,
        StepId.ReleaseGate => d.ReleaseGate,
        StepId.GateSlide => d.GateSlide,
        _ => throw new ArgumentOutOfRangeException(nameof(id)),
    };

    /// <summary>Sum of step durations for an unfaulted cycle (alignment excluding settle/vision time).</summary>
    public static double NominalCycleSeconds(SimulationOptions o) =>
        Enum.GetValues<StepId>().Sum(id => BaseDuration(id, o.Durations)) + o.VisionResponseMs / 1000.0;
}
