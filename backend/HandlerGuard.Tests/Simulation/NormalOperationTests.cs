using HandlerGuard.Core.Common;
using HandlerGuard.Core.Simulation;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Simulation;

public class NormalOperationTests
{
    [Fact]
    public void Engine_is_stopped_and_idle_until_started()
    {
        var engine = NewEngine(start: false);

        engine.Advance(TimeSpan.FromSeconds(5));

        Assert.Equal(SimulationMode.Stopped, engine.Mode);
        Assert.Equal(MachineState.Idle, engine.State);
        Assert.Equal(0, engine.SimTime);
    }

    [Fact]
    public void First_cycle_visits_every_state_in_order_and_sorts_one_device()
    {
        var engine = NewEngine();
        var visited = new List<MachineState> { engine.State };
        engine.EventRaised += e =>
        {
            if (e.Type == EventType.StateChanged)
            {
                visited.Add(engine.State);
            }
        };

        RunUntil(engine, e => e.Counters.Processed == 1, 30, "first device sorted");

        Assert.Equal(
            [MachineState.Idle, MachineState.Loading, MachineState.Picking, MachineState.Moving, MachineState.Testing, MachineState.Sorting],
            visited.Take(6));
        Assert.Equal(1, engine.Counters.Processed);
    }

    [Fact]
    public void Completed_cycle_time_matches_the_nominal_cycle_program()
    {
        var engine = NewEngine();

        RunUntil(engine, e => e.Counters.Processed >= 3, 90, "three devices");

        var expected = CycleProgram.NominalCycleSeconds(engine.Options);
        Assert.InRange(engine.CurrentTelemetry.CycleTimeSec, expected - 0.3, expected + 0.5);
    }

    [Fact]
    public void Normal_operation_stays_near_baseline_and_raises_no_alarms()
    {
        var engine = NewEngine(seed: 7);

        Run(engine, 600);

        var o = engine.Options;
        Assert.Empty(engine.Alarms);
        Assert.NotEqual(MachineState.Faulted, engine.State);
        var hold = engine.RecentTelemetry.Where(s => s.VacuumStable).Select(s => s.VacuumKpa).ToList();
        Assert.NotEmpty(hold);
        Assert.InRange(hold.Average(), o.VacuumHoldKpa - 1.5, o.VacuumHoldKpa + 1.5);
        Assert.InRange(hold.Min(), o.VacuumWarnKpa + 5, o.VacuumHoldKpa);
        var pos = engine.RecentTelemetry.Select(s => s.PositioningErrorUm).ToList();
        Assert.InRange(pos.Average(), o.PositioningErrorUm - 1, o.PositioningErrorUm + 1);
        Assert.True(pos.Max() < o.PositioningWarnUm);
        Assert.True(engine.RecentTelemetry.Max(s => s.MotorCurrentA) < o.MotorWarnA);
        Assert.True(engine.RecentTelemetry.Max(s => s.VisionResponseMs) < o.VisionWarnMs);
        Assert.InRange(engine.CurrentTelemetry.TemperatureC, 35, 44);
        Assert.Equal(100, engine.CurrentTelemetry.PickSuccessRatePct);
        Assert.Equal(100, engine.CurrentTelemetry.AvailabilityPct);
        Assert.True(engine.Counters.Processed >= 40);
    }

    [Fact]
    public void Throughput_counters_are_consistent_and_yield_is_plausible()
    {
        var engine = NewEngine(seed: 3);

        RunUntil(engine, e => e.Counters.Processed >= 60, 1200, "60 devices");

        var c = engine.Counters;
        Assert.Equal(c.Processed, c.Passed + c.Failed);
        Assert.InRange((double)c.Passed / c.Processed, 0.8, 1.0);
        Assert.Equal(0, c.Dropped);
        Assert.Equal(0, c.PickFailures);
    }

    [Fact]
    public void Input_tray_is_refilled_after_it_is_emptied()
    {
        var engine = NewEngine();
        var refills = 0;
        engine.EventRaised += e => refills += e.Type == EventType.TrayRefilled ? 1 : 0;

        RunUntil(engine, e => e.Counters.Processed >= e.Options.TrayCapacity + 1, 400, "tray exhausted and refilled");

        Assert.Equal(2, refills);
        Assert.Equal(2, engine.GetSnapshot().Tray.TrayNumber);
    }

    [Fact]
    public void Same_seed_gives_identical_telemetry_and_events_and_different_seed_differs()
    {
        var a = NewEngine(seed: 42);
        var b = NewEngine(seed: 42);
        var c = NewEngine(seed: 43);

        Run(a, 120);
        Run(b, 120);
        Run(c, 120);

        Assert.Equal(a.RecentTelemetry, b.RecentTelemetry);
        Assert.Equal(a.Events.Select(e => (e.Type, e.Message, e.SimTime)), b.Events.Select(e => (e.Type, e.Message, e.SimTime)));
        Assert.NotEqual(a.RecentTelemetry.Select(s => s.VacuumKpa), c.RecentTelemetry.Select(s => s.VacuumKpa));
    }

    [Fact]
    public void Advance_is_independent_of_how_the_time_is_chunked()
    {
        var oneShot = NewEngine(seed: 5);
        var chunked = NewEngine(seed: 5);

        oneShot.Advance(TimeSpan.FromSeconds(30));
        for (var i = 0; i < 300; i++)
        {
            chunked.Advance(TimeSpan.FromSeconds(0.1));
        }

        Assert.Equal(oneShot.RecentTelemetry, chunked.RecentTelemetry);
        Assert.Equal(oneShot.State, chunked.State);
    }

    [Fact]
    public void Pause_freezes_time_and_resume_continues()
    {
        var engine = NewEngine();
        Run(engine, 5);
        engine.Pause();
        var t = engine.SimTime;
        var samples = engine.RecentTelemetry.Count;

        engine.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(SimulationMode.Paused, engine.Mode);
        Assert.Equal(t, engine.SimTime);
        Assert.Equal(samples, engine.RecentTelemetry.Count);
        engine.Resume();
        Run(engine, 1);
        Assert.True(engine.SimTime > t);
    }

    [Fact]
    public void Invalid_commands_are_rejected_with_conflicts()
    {
        var engine = NewEngine();

        Assert.Equal("already_running", Assert.Throws<ConflictException>(engine.Start).Code);
        Assert.Equal("not_paused", Assert.Throws<ConflictException>(engine.Resume).Code);
        engine.Pause();
        Assert.Equal("not_running", Assert.Throws<ConflictException>(engine.Pause).Code);
        Assert.Equal("invalid_speed", Assert.Throws<ValidationException>(() => engine.SetSpeed(100)).Code);
    }

    [Fact]
    public void Reset_clears_the_session_and_starts_a_new_one_in_stopped_mode()
    {
        var engine = NewEngine();
        RunUntil(engine, e => e.Counters.Processed >= 2, 60, "two devices");

        engine.Reset();

        Assert.Equal(SimulationMode.Stopped, engine.Mode);
        Assert.Equal(MachineState.Idle, engine.State);
        Assert.Equal(0, engine.SimTime);
        Assert.Equal(0, engine.Counters.Processed);
        Assert.Equal(2, engine.SessionNumber);
        Assert.Empty(engine.Alarms);
        Assert.Empty(engine.RecentTelemetry);
    }

    [Fact]
    public void Request_idle_finishes_the_current_device_then_goes_idle()
    {
        var engine = NewEngine();
        RunUntil(engine, e => e.State == MachineState.Testing, 30, "testing");

        engine.RequestIdle();
        RunUntil(engine, e => e.State == MachineState.Idle, 30, "idle");
        Run(engine, 5);

        Assert.Equal(MachineState.Idle, engine.State);
        Assert.Equal(1, engine.Counters.Processed);
    }

    [Fact]
    public void Snapshot_describes_a_physically_consistent_machine()
    {
        var engine = NewEngine();
        var o = engine.Options;

        for (var i = 0; i < 2000; i++)
        {
            engine.Tick();
            var snap = engine.GetSnapshot();

            Assert.InRange(snap.Arm.X, -0.5, o.GateX + 0.5);
            Assert.InRange(snap.Arm.Z, -0.5, o.PickZ + 0.5);
            Assert.Equal(snap.Devices.Count, snap.Devices.Select(d => d.Id).Distinct().Count());
            Assert.True(snap.Devices.Count(d => d.Location == DeviceLocation.Gripper) <= 1);
            Assert.True(snap.Devices.Count(d => d.Location is DeviceLocation.Stage or DeviceLocation.Socket or DeviceLocation.Gate) <= 1);
            Assert.Equal(Enum.GetValues<ComponentId>().Length, snap.Components.Count);
            Assert.InRange(Math.Abs(snap.Telemetry.AxisX - snap.Arm.X), 0, 0.01);
            if (snap.Arm.CarryingDeviceId is { } id)
            {
                var d = snap.Devices.Single(x => x.Id == id);
                Assert.Equal(DeviceLocation.Gripper, d.Location);
                Assert.InRange(Math.Abs(snap.Arm.X - d.X), 0, 0.06);
            }
        }
    }

    [Fact]
    public void Events_are_ordered_and_timestamps_follow_simulated_time()
    {
        var engine = NewEngine();
        Run(engine, 60);

        var ids = engine.Events.Select(e => e.Id).ToList();
        Assert.Equal(ids.OrderBy(x => x), ids);
        Assert.Equal(engine.Events.Select(e => e.SimTime).OrderBy(x => x), engine.Events.Select(e => e.SimTime));
        // Timestamps are clock times taken from the injected (wall) clock, never derived from simulated elapsed time.
        Assert.All(engine.Events, e => Assert.Equal(Epoch, e.Timestamp));
    }
}
