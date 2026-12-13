using HandlerGuard.Core.Common;

namespace HandlerGuard.Core.Simulation;

public sealed class InvalidStateTransitionException : DomainException
{
    public InvalidStateTransitionException(MachineState from, MachineState to)
        : base($"Invalid machine state transition {from} → {to}.", "invalid_transition")
    {
        From = from;
        To = to;
    }

    public MachineState From { get; }

    public MachineState To { get; }
}

/// <summary>
/// Explicit transition table for the handler. All state changes in the engine go through
/// <see cref="TransitionTo"/> so an illegal sequence can never be produced silently.
/// </summary>
public sealed class MachineStateMachine
{
    private static readonly IReadOnlyDictionary<MachineState, MachineState[]> Allowed =
        new Dictionary<MachineState, MachineState[]>
        {
            [MachineState.Idle] = [MachineState.Loading, MachineState.Faulted],
            [MachineState.Loading] = [MachineState.Picking, MachineState.Faulted],
            // Picking → Loading: failed pick, device is re-presented by the tray.
            [MachineState.Picking] = [MachineState.Moving, MachineState.Loading, MachineState.Faulted],
            // Moving → Loading: device dropped in transit, cycle aborted.
            [MachineState.Moving] = [MachineState.Testing, MachineState.Loading, MachineState.Faulted],
            [MachineState.Testing] = [MachineState.Sorting, MachineState.Faulted],
            [MachineState.Sorting] = [MachineState.Loading, MachineState.Idle, MachineState.Faulted],
            // A fault can only be left through an (operator approved) recovery.
            [MachineState.Faulted] = [MachineState.Recovering],
            // Recovering → Faulted: recovery verification failed.
            [MachineState.Recovering] = [MachineState.Idle, MachineState.Faulted],
        };

    public MachineState Current { get; private set; } = MachineState.Idle;

    public static bool IsAllowed(MachineState from, MachineState to) => Allowed[from].Contains(to);

    public static IReadOnlyCollection<MachineState> NextStates(MachineState from) => Allowed[from];

    public bool CanTransitionTo(MachineState next) => IsAllowed(Current, next);

    /// <summary>Moves to <paramref name="next"/> or throws <see cref="InvalidStateTransitionException"/>.</summary>
    public void TransitionTo(MachineState next)
    {
        if (!CanTransitionTo(next))
        {
            throw new InvalidStateTransitionException(Current, next);
        }

        Current = next;
    }

    /// <summary>Hard reset used by <c>SimulationEngine.Reset</c>; deliberately not a regular transition.</summary>
    public void ForceReset() => Current = MachineState.Idle;
}
