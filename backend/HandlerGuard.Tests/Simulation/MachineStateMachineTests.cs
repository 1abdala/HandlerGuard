using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Tests.Simulation;

public class MachineStateMachineTests
{
    private static readonly (MachineState From, MachineState To)[] ValidTransitions =
    [
        (MachineState.Idle, MachineState.Loading),
        (MachineState.Loading, MachineState.Picking),
        (MachineState.Picking, MachineState.Moving),
        (MachineState.Picking, MachineState.Loading),
        (MachineState.Moving, MachineState.Testing),
        (MachineState.Moving, MachineState.Loading),
        (MachineState.Testing, MachineState.Sorting),
        (MachineState.Sorting, MachineState.Loading),
        (MachineState.Sorting, MachineState.Idle),
        (MachineState.Faulted, MachineState.Recovering),
        (MachineState.Recovering, MachineState.Idle),
        (MachineState.Recovering, MachineState.Faulted),
        (MachineState.Idle, MachineState.Faulted),
        (MachineState.Loading, MachineState.Faulted),
        (MachineState.Picking, MachineState.Faulted),
        (MachineState.Moving, MachineState.Faulted),
        (MachineState.Testing, MachineState.Faulted),
        (MachineState.Sorting, MachineState.Faulted),
    ];

    public static IEnumerable<object[]> AllPairs() =>
        from source in Enum.GetValues<MachineState>()
        from target in Enum.GetValues<MachineState>()
        select new object[] { source, target };

    [Theory]
    [MemberData(nameof(AllPairs))]
    public void Transition_table_allows_exactly_the_documented_transitions(MachineState from, MachineState to)
    {
        var expected = ValidTransitions.Contains((from, to));

        Assert.Equal(expected, MachineStateMachine.IsAllowed(from, to));
    }

    [Fact]
    public void Starts_idle_and_walks_the_nominal_cycle()
    {
        var sm = new MachineStateMachine();
        Assert.Equal(MachineState.Idle, sm.Current);

        foreach (var next in new[] { MachineState.Loading, MachineState.Picking, MachineState.Moving, MachineState.Testing, MachineState.Sorting, MachineState.Loading })
        {
            sm.TransitionTo(next);
            Assert.Equal(next, sm.Current);
        }
    }

    [Theory]
    [InlineData(MachineState.Idle, MachineState.Testing)]
    [InlineData(MachineState.Faulted, MachineState.Loading)]
    [InlineData(MachineState.Faulted, MachineState.Idle)]
    [InlineData(MachineState.Testing, MachineState.Picking)]
    [InlineData(MachineState.Recovering, MachineState.Loading)]
    public void Invalid_transition_throws_and_leaves_state_unchanged(MachineState from, MachineState to)
    {
        var sm = new MachineStateMachine();
        Drive(sm, from);

        var ex = Assert.Throws<InvalidStateTransitionException>(() => sm.TransitionTo(to));

        Assert.Equal(from, sm.Current);
        Assert.Equal("invalid_transition", ex.Code);
        Assert.Equal(from, ex.From);
        Assert.Equal(to, ex.To);
    }

    [Fact]
    public void A_fault_can_only_be_left_through_recovering()
    {
        var sm = new MachineStateMachine();
        sm.TransitionTo(MachineState.Faulted);

        Assert.Equal([MachineState.Recovering], MachineStateMachine.NextStates(MachineState.Faulted));
    }

    private static void Drive(MachineStateMachine sm, MachineState target)
    {
        var path = target switch
        {
            MachineState.Idle => Array.Empty<MachineState>(),
            MachineState.Testing => [MachineState.Loading, MachineState.Picking, MachineState.Moving, MachineState.Testing],
            MachineState.Faulted => [MachineState.Faulted],
            MachineState.Recovering => [MachineState.Faulted, MachineState.Recovering],
            _ => throw new ArgumentOutOfRangeException(nameof(target)),
        };
        foreach (var s in path)
        {
            sm.TransitionTo(s);
        }
    }
}
