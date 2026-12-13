using HandlerGuard.Core.Common;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Simulation;

public class FaultScenarioTests
{
    public static IEnumerable<object[]> FaultsAndSeeds() =>
        from type in Enum.GetValues<FaultType>()
        from seed in new ulong[] { 1, 2, 3, 4, 5, 6, 7, 8 }
        select new object[] { type, seed };

    private static SimulationEngine WarmedUp(ulong seed, double seconds = 25)
    {
        var engine = NewEngine(seed);
        Run(engine, seconds);
        return engine;
    }

    // ----- common behaviour -----

    [Theory]
    [MemberData(nameof(FaultsAndSeeds))]
    public void Every_fault_eventually_faults_the_machine_on_the_expected_component_with_expected_alarms(FaultType type, ulong seed)
    {
        var engine = WarmedUp(seed);
        Assert.Empty(engine.Alarms);
        var definition = FaultCatalog.Get(type);
        engine.InjectFault(type);

        RunUntil(engine, e => e.State == MachineState.Faulted, 60, $"{type} to fault the machine");

        var snapshot = engine.GetSnapshot();
        var component = snapshot.Components.Single(c => c.Id == definition.AffectedComponent);
        Assert.Equal(ComponentStatus.Fault, component.Status);
        Assert.Contains(engine.ActiveAlarms, a => a.Severity == AlarmSeverity.Fault && a.Component == definition.AffectedComponent);
        Assert.All(engine.Alarms, a => Assert.Contains(a.Code, definition.ExpectedAlarmCodes.Concat([FaultCatalog.AlarmDeviceDropped])));
        Assert.Contains(snapshot.Components.Where(c => c.Id != definition.AffectedComponent), c => c.Status == ComponentStatus.Normal);
        Assert.False(engine.CurrentTelemetry.Available);
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak)]
    [InlineData(FaultType.AxisDrift)]
    [InlineData(FaultType.VisionTimeout)]
    public void Injection_alone_does_not_fault_the_machine_or_raise_alarms(FaultType type)
    {
        var engine = WarmedUp(1);

        engine.InjectFault(type);

        Assert.NotEqual(MachineState.Faulted, engine.State);
        Assert.Empty(engine.Alarms);
        Assert.Equal(type.ToString(), engine.InjectedFault?.Type);
        Assert.Contains(engine.Events, e => e.Type == EventType.FaultInjected);
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak)]
    [InlineData(FaultType.AxisDrift)]
    [InlineData(FaultType.VisionTimeout)]
    public void Fault_timeline_is_reproducible_for_a_given_seed(FaultType type)
    {
        double TimeToFault()
        {
            var e = WarmedUp(11);
            e.InjectFault(type);
            return RunUntil(e, x => x.State == MachineState.Faulted, 60);
        }

        Assert.Equal(TimeToFault(), TimeToFault());
    }

    [Fact]
    public void Warning_alarms_precede_the_fault_alarm_for_each_fault()
    {
        foreach (var (type, warning, fault) in new[]
        {
            (FaultType.VacuumLeak, FaultCatalog.AlarmVacLow, FaultCatalog.AlarmPickFailRepeat),
            (FaultType.AxisDrift, FaultCatalog.AlarmPosWarn, FaultCatalog.AlarmAxisDrift),
            (FaultType.VisionTimeout, FaultCatalog.AlarmVisionSlow, FaultCatalog.AlarmVisionTimeout),
        })
        {
            var engine = WarmedUp(1);
            engine.InjectFault(type);
            RunUntil(engine, e => e.State == MachineState.Faulted, 60);

            var w = engine.Alarms.First(a => a.Code == warning);
            var f = engine.Alarms.First(a => a.Code == fault || a.Code == FaultCatalog.AlarmVacLeak);
            Assert.True(w.RaisedAtSimTime <= f.RaisedAtSimTime, $"{type}: warning {warning} must not come after fault {f.Code}");
        }
    }

    // ----- vacuum leak -----

    [Fact]
    public void Vacuum_leak_lowers_hold_vacuum_increases_pick_failures_and_can_drop_devices()
    {
        var dropped = 0;
        var failures = 0;
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var engine = WarmedUp(seed);
            var before = Window(engine, 20).Where(s => s.VacuumStable).Average(s => s.VacuumKpa);
            engine.InjectFault(FaultType.VacuumLeak);
            RunUntil(engine, e => e.State == MachineState.Faulted, 60);

            var late = Window(engine, 4).Where(s => s.VacuumStable).Select(s => s.VacuumKpa).ToList();
            Assert.NotEmpty(late);
            Assert.True(late.Average() < before - 15, $"seed {seed}: hold vacuum {late.Average():F1} should be well below baseline {before:F1}");
            Assert.True(engine.Counters.PickFailures >= 2, $"seed {seed}: expected repeated pick failures");
            Assert.True(engine.CurrentTelemetry.PickSuccessRatePct < 100);
            dropped += engine.Counters.Dropped;
            failures += engine.Counters.PickFailures;
        }

        Assert.True(failures >= 12 * 2);
        Assert.True(dropped >= 1, "across 12 seeds at least one device must have been dropped (device handling error)");
    }

    [Fact]
    public void Vacuum_leak_leaves_other_metrics_at_baseline()
    {
        var engine = WarmedUp(2);
        engine.InjectFault(FaultType.VacuumLeak);
        RunUntil(engine, e => e.State == MachineState.Faulted, 60);

        var o = engine.Options;
        Assert.True(Window(engine, 15).Max(s => s.PositioningErrorUm) < o.PositioningWarnUm);
        Assert.True(Window(engine, 15).Max(s => s.VisionResponseMs) < o.VisionWarnMs);
    }

    // ----- axis drift -----

    [Fact]
    public void Axis_drift_raises_positioning_error_current_and_cycle_time()
    {
        var engine = WarmedUp(1);
        var baselineCycle = engine.CurrentTelemetry.CycleTimeSec;
        var baselineCurrent = Window(engine, 20).Where(s => s.MotorCurrentA > 0.9).Average(s => s.MotorCurrentA);
        engine.InjectFault(FaultType.AxisDrift);

        var checkpoints = new List<double>();
        RunUntil(engine, e =>
        {
            if (Math.Abs((e.SimTime % 5) - 0) < 0.05)
            {
                checkpoints.Add(Window(e, 2).Average(s => s.PositioningErrorUm));
            }

            return e.State == MachineState.Faulted;
        }, 60);

        Assert.True(checkpoints.Count >= 3);
        Assert.Equal(checkpoints.OrderBy(x => x), checkpoints);
        Assert.True(checkpoints[^1] > engine.Options.PositioningWarnUm);
        var lateCurrent = Window(engine, 6).Where(s => s.MotorCurrentA > 0.9).Average(s => s.MotorCurrentA);
        Assert.True(lateCurrent > baselineCurrent + 0.4, $"motor current {lateCurrent:F2} should exceed baseline {baselineCurrent:F2}");
        Assert.True(engine.CurrentTelemetry.CycleTimeSec > baselineCycle + 0.5, "cycle time should lengthen from alignment settling");
        Assert.Contains(engine.Alarms, a => a.Code == FaultCatalog.AlarmPosWarn);
        Assert.Contains(engine.Alarms, a => a.Code == FaultCatalog.AlarmAxisDrift);
        Assert.Equal(ComponentStatus.Fault, engine.GetSnapshot().Components.Single(c => c.Id == ComponentId.PositioningStage).Status);
    }

    // ----- vision timeout -----

    [Fact]
    public void Vision_timeout_slows_responses_then_interrupts_processing_with_the_device_held_at_the_stage()
    {
        var engine = WarmedUp(1);
        var baseline = Window(engine, 20).Average(s => s.VisionResponseMs);
        engine.InjectFault(FaultType.VisionTimeout);

        RunUntil(engine, e => e.State == MachineState.Faulted, 60);

        Assert.True(baseline < 200);
        var snapshot = engine.GetSnapshot();
        Assert.Contains(engine.Alarms, a => a.Code == FaultCatalog.AlarmVisionSlow);
        var timeout = engine.Alarms.Single(a => a.Code == FaultCatalog.AlarmVisionTimeout);
        Assert.Equal(ComponentId.VisionCamera, timeout.Component);
        Assert.Contains("timed out", timeout.Message);
        Assert.Contains(snapshot.Devices, d => d.Location == DeviceLocation.Stage && d.Status == DeviceStatus.Held);
        Assert.Contains("Aligning", snapshot.Step);
        Assert.True(engine.CurrentTelemetry.VisionResponseMs > engine.Options.VisionTimeoutMs);
        Assert.Equal(0, snapshot.Counters.Passed + snapshot.Counters.Failed - engine.Counters.Processed);
    }

    // ----- injection rules -----

    [Fact]
    public void Injection_requires_a_started_simulation()
    {
        var engine = NewEngine(start: false);

        Assert.Equal("not_started", Assert.Throws<ConflictException>(() => engine.InjectFault(FaultType.VacuumLeak)).Code);
    }

    [Fact]
    public void Only_one_fault_can_be_injected_at_a_time()
    {
        var engine = WarmedUp(1, 5);
        engine.InjectFault(FaultType.AxisDrift);

        Assert.Equal("fault_already_injected", Assert.Throws<ConflictException>(() => engine.InjectFault(FaultType.VacuumLeak)).Code);
    }

    [Fact]
    public void Withdrawing_an_unfaulted_scenario_restores_baseline_and_clears_warnings()
    {
        var engine = WarmedUp(1);
        engine.InjectFault(FaultType.VisionTimeout);
        RunUntil(engine, e => e.ActiveAlarms.Any(a => a.Code == FaultCatalog.AlarmVisionSlow), 20, "slow-vision warning");
        Assert.NotEqual(MachineState.Faulted, engine.State);

        engine.ClearInjectedFault();
        Run(engine, 4);

        Assert.Null(engine.InjectedFault);
        Assert.Empty(engine.ActiveAlarms);
        Assert.True(engine.CurrentTelemetry.VisionResponseMs < 250);
        Assert.NotEqual(MachineState.Faulted, engine.State);
    }

    [Fact]
    public void A_faulted_machine_cannot_be_cleared_without_recovery()
    {
        var engine = WarmedUp(1);
        engine.InjectFault(FaultType.AxisDrift);
        RunUntil(engine, e => e.State == MachineState.Faulted, 60);

        var ex = Assert.Throws<ConflictException>(engine.ClearInjectedFault);

        Assert.Equal("recovery_required", ex.Code);
        Assert.Equal(MachineState.Faulted, engine.State);
        Assert.NotNull(engine.InjectedFault);
    }

    [Fact]
    public void Clearing_when_nothing_is_injected_is_a_conflict()
    {
        var engine = WarmedUp(1, 2);

        Assert.Equal("no_fault_injected", Assert.Throws<ConflictException>(engine.ClearInjectedFault).Code);
    }

    [Fact]
    public void Faulted_machine_holds_position_and_stops_processing_devices()
    {
        var engine = WarmedUp(1);
        engine.InjectFault(FaultType.VisionTimeout);
        RunUntil(engine, e => e.State == MachineState.Faulted, 60);
        var processed = engine.Counters.Processed;
        var arm = engine.GetSnapshot().Arm;

        Run(engine, 30);

        Assert.Equal(processed, engine.Counters.Processed);
        Assert.Equal(arm.X, engine.GetSnapshot().Arm.X);
        Assert.Equal(arm.Z, engine.GetSnapshot().Arm.Z);
        Assert.Equal(MachineState.Faulted, engine.State);
    }

    [Fact]
    public void Availability_drops_while_faulted()
    {
        var engine = WarmedUp(1);
        engine.InjectFault(FaultType.VisionTimeout);
        RunUntil(engine, e => e.State == MachineState.Faulted, 60);
        var at = engine.CurrentTelemetry.AvailabilityPct;

        Run(engine, 30);

        Assert.True(engine.CurrentTelemetry.AvailabilityPct < at);
        Assert.True(engine.CurrentTelemetry.AvailabilityPct < 95);
    }

    [Fact]
    public void Catalog_defines_a_complete_scenario_for_every_fault()
    {
        Assert.Equal(Enum.GetValues<FaultType>().Length, FaultCatalog.Faults.Count);
        foreach (var f in FaultCatalog.Faults)
        {
            Assert.False(string.IsNullOrWhiteSpace(f.ExpectedRootCause));
            Assert.NotEmpty(f.ExpectedAlarmCodes);
            Assert.NotEmpty(f.ExpectedSymptoms);
            var action = FaultCatalog.GetAction(f.RecoveryAction);
            Assert.NotEmpty(action.Steps);
            Assert.InRange(action.RepairStepIndex, 0, action.Steps.Count - 1);
        }

        Assert.True(FaultCatalog.TryParseFault("vacuumleak", out var parsed));
        Assert.Equal(FaultType.VacuumLeak, parsed);
        Assert.False(FaultCatalog.TryParseFault("explode", out _));
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak, false, "VacuumLeak")]
    [InlineData(FaultType.AxisDrift, true, "AxisDrift;failsOnce")]
    public void The_fault_injected_event_carries_its_scenario_so_consumers_do_not_need_the_machine_to_still_have_it_injected(FaultType type, bool failsOnce, string expectedCode)
    {
        var engine = NewEngine(1);
        Run(engine, 2);

        engine.InjectFault(type, failsOnce);
        engine.ClearInjectedFault(); // withdrawn before anyone processed the event

        var injected = engine.Events.Single(e => e.Type == EventType.FaultInjected);
        Assert.Equal(expectedCode, injected.Code);
        Assert.Null(engine.InjectedFault);
    }
}
