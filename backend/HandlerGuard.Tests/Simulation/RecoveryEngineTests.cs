using HandlerGuard.Core.Common;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Recovery;
using HandlerGuard.Core.Simulation;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Simulation;

public class RecoveryEngineTests
{
    private static SimulationEngine Faulted(FaultType type, ulong seed = 1, bool failsOnce = false)
    {
        var engine = NewEngine(seed);
        Run(engine, 25);
        engine.InjectFault(type, failsOnce);
        RunUntil(engine, e => e.State == MachineState.Faulted, 60, $"{type} fault");
        return engine;
    }

    private static RecoveryAuthorization Auth(RecoveryAction action) =>
        RecoveryPolicy.Authorize("P-1", action, "operator", Epoch);

    [Theory]
    [InlineData(FaultType.VacuumLeak, RecoveryAction.ReplaceVacuumCup)]
    [InlineData(FaultType.AxisDrift, RecoveryAction.RecalibrateAxis)]
    [InlineData(FaultType.VisionTimeout, RecoveryAction.RestartVisionSystem)]
    public void Approved_recovery_returns_the_machine_to_normal_operation(FaultType type, RecoveryAction action)
    {
        var engine = Faulted(type);
        var processedBefore = engine.Counters.Processed;

        engine.BeginRecovery(Auth(action));
        Assert.Equal(MachineState.Recovering, engine.State);
        Assert.NotNull(engine.GetSnapshot().Recovery);
        RunUntil(engine, e => e.State != MachineState.Recovering, 30, "recovery to finish");

        Assert.Equal(MachineState.Idle, engine.State);
        Assert.Null(engine.InjectedFault);
        Assert.Empty(engine.ActiveAlarms);
        Assert.All(engine.GetSnapshot().Components, c => Assert.Equal(ComponentStatus.Normal, c.Status));
        Assert.Contains(engine.Events, e => e.Type == EventType.RecoveryCompleted);

        // It resumes producing devices with baseline telemetry and no new alarms.
        RunUntil(engine, e => e.Counters.Processed >= processedBefore + 3, 120, "three more devices");
        Assert.Empty(engine.ActiveAlarms);
        var o = engine.Options;
        Assert.True(Window(engine, 20).Max(s => s.PositioningErrorUm) < o.PositioningWarnUm);
        Assert.True(Window(engine, 20).Max(s => s.VisionResponseMs) < o.VisionWarnMs);
        Assert.True(Window(engine, 20).Where(s => s.VacuumStable).Min(s => s.VacuumKpa) > o.VacuumWarnKpa);
        Assert.True(engine.CurrentTelemetry.Available);
    }

    [Fact]
    public void Repair_takes_effect_during_recovery_before_it_completes()
    {
        var engine = Faulted(FaultType.VisionTimeout);
        Assert.True(engine.CurrentTelemetry.VisionResponseMs > 1000);

        engine.BeginRecovery(Auth(RecoveryAction.RestartVisionSystem));
        Run(engine, 2);

        Assert.Equal(MachineState.Recovering, engine.State);
        Assert.True(engine.CurrentTelemetry.VisionResponseMs < 250);
    }

    [Fact]
    public void Recovery_purges_a_held_device_and_records_it()
    {
        var engine = Faulted(FaultType.VisionTimeout);

        engine.BeginRecovery(Auth(RecoveryAction.RestartVisionSystem));
        RunUntil(engine, e => e.State == MachineState.Idle, 30);

        Assert.Equal(1, engine.Counters.Purged);
        Assert.Contains(engine.Events, e => e.Type == EventType.DevicePurged);
        Assert.DoesNotContain(engine.GetSnapshot().Devices, d => d.Location == DeviceLocation.Stage);
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak, RecoveryAction.RecalibrateAxis)]
    [InlineData(FaultType.VacuumLeak, RecoveryAction.RestartVisionSystem)]
    [InlineData(FaultType.AxisDrift, RecoveryAction.ReplaceVacuumCup)]
    [InlineData(FaultType.VisionTimeout, RecoveryAction.RecalibrateAxis)]
    public void An_action_that_does_not_address_the_active_fault_is_blocked(FaultType type, RecoveryAction wrong)
    {
        var engine = Faulted(type);

        var ex = Assert.Throws<ConflictException>(() => engine.BeginRecovery(Auth(wrong)));

        Assert.Equal("action_incompatible", ex.Code);
        Assert.Equal(MachineState.Faulted, engine.State);
        Assert.NotNull(engine.InjectedFault);
    }

    [Fact]
    public void Recovery_is_refused_when_the_machine_is_not_faulted()
    {
        var engine = NewEngine();
        Run(engine, 10);

        var ex = Assert.Throws<ConflictException>(() => engine.BeginRecovery(Auth(RecoveryAction.ReplaceVacuumCup)));

        Assert.Equal("machine_not_faulted", ex.Code);
    }

    [Fact]
    public void Recovery_while_already_recovering_is_refused()
    {
        var engine = Faulted(FaultType.AxisDrift);
        engine.BeginRecovery(Auth(RecoveryAction.RecalibrateAxis));

        Assert.Equal("machine_not_faulted", Assert.Throws<ConflictException>(() => engine.BeginRecovery(Auth(RecoveryAction.RecalibrateAxis))).Code);
    }

    [Fact]
    public void A_failed_recovery_returns_to_faulted_with_an_alarm_and_a_second_attempt_succeeds()
    {
        var engine = Faulted(FaultType.AxisDrift, failsOnce: true);

        engine.BeginRecovery(Auth(RecoveryAction.RecalibrateAxis));
        RunUntil(engine, e => e.State != MachineState.Recovering, 30);

        Assert.Equal(MachineState.Faulted, engine.State);
        Assert.Contains(engine.ActiveAlarms, a => a.Code == FaultCatalog.AlarmRecoveryFailed);
        Assert.Contains(engine.Events, e => e.Type == EventType.RecoveryFailed);
        Assert.NotNull(engine.InjectedFault);
        Assert.True(engine.CurrentTelemetry.PositioningErrorUm > engine.Options.PositioningFaultUm, "the failed recovery must not repair the axis");

        engine.BeginRecovery(Auth(RecoveryAction.RecalibrateAxis));
        RunUntil(engine, e => e.State != MachineState.Recovering, 30);

        Assert.Equal(MachineState.Idle, engine.State);
        Assert.Empty(engine.ActiveAlarms);
        Assert.Null(engine.InjectedFault);
    }

    [Fact]
    public void Authorization_requires_a_proposal_and_an_operator()
    {
        Assert.Equal("proposal_required", Assert.Throws<ValidationException>(() => RecoveryPolicy.Authorize(" ", RecoveryAction.RecalibrateAxis, "op", Epoch)).Code);
        Assert.Equal("operator_required", Assert.Throws<ValidationException>(() => RecoveryPolicy.Authorize("P", RecoveryAction.RecalibrateAxis, "", Epoch)).Code);
        Assert.Throws<ArgumentNullException>(() => NewEngine().BeginRecovery(null!));
    }

    [Theory]
    [InlineData("ReplaceVacuumCup", true)]
    [InlineData("replacevacuumcup", true)]
    [InlineData(" RecalibrateAxis ", true)]
    [InlineData("RestartVisionSystem", true)]
    [InlineData("FormatDisk", false)]
    [InlineData("OverrideSafetyInterlock", false)]
    [InlineData("RecalibrateAxis; DROP TABLE", false)]
    [InlineData("1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_allowlisted_action_names_parse(string? name, bool expected)
    {
        Assert.Equal(expected, RecoveryPolicy.TryParseAction(name, out _));
    }
}
