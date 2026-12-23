using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Recovery;
using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Tests.Simulation;

/// <summary>
/// The motion the 3D scene draws. The meshes themselves are checked in the browser; these tests keep the rules that make the
/// drawing free of collisions: the arm is clear before anything else moves, and every device rests on something.
/// </summary>
public class MotionTests
{
    /// <summary>Half the side of a device including its leads.</summary>
    private const double HalfDevice = 9.8;

    private static SimulationEngine Started(ulong seed = 1)
    {
        var engine = new SimulationEngine(new SimulationOptions { Seed = seed });
        engine.Start();
        return engine;
    }

    private static MotionFrame Tick(SimulationEngine engine)
    {
        engine.Tick();
        return engine.GetSnapshot().Motion[^1];
    }

    [Fact]
    public void The_contactor_leaves_its_park_position_only_while_the_arm_is_fully_raised()
    {
        var engine = Started();
        var pressed = 0;
        for (var i = 0; i < 3000; i++)
        {
            var m = Tick(engine);
            if (m.ContactorSlide > 0)
            {
                Assert.True(m.ArmZ < 0.01, $"arm at Z {m.ArmZ} with the contactor out at t={m.T}");
            }

            if (m.ContactorPress > 0)
            {
                Assert.Equal(1, m.ContactorSlide);
                pressed++;
            }
        }

        Assert.True(pressed > 100);
    }

    [Fact]
    public void The_gate_carries_the_device_until_it_slides_into_the_bin()
    {
        var engine = Started();
        double? lastZ = null;
        var sorted = 0;
        for (var i = 0; i < 1500; i++)
        {
            var m = Tick(engine);
            if (m.Device is not { Location: DeviceLocation.Gate or DeviceLocation.PassBin or DeviceLocation.FailBin } d)
            {
                lastZ = null;
                continue;
            }

            if (lastZ is null)
            {
                Assert.Equal(HandlerMechanics.GatePivotZ + HandlerMechanics.GateSurfaceOffset + HandlerMechanics.DeviceRest, d.Z, 1);
            }
            else
            {
                Assert.True(d.Z <= lastZ + 0.1, "a device on the gate never rises");
            }

            lastZ = d.Z;
            if (d.Location != DeviceLocation.Gate)
            {
                sorted++;
                Assert.Equal(0, d.Tilt);
            }
        }

        Assert.True(sorted > 5);
    }

    [Fact]
    public void Devices_in_a_bin_never_overlap_and_a_full_bin_is_emptied()
    {
        var engine = Started();
        var largest = 0;
        for (var i = 0; i < 40 * 120; i++)
        {
            engine.Tick();
            foreach (var bin in engine.GetSnapshot().Devices.Where(d => d.Location is DeviceLocation.PassBin or DeviceLocation.FailBin).GroupBy(d => d.Location))
            {
                var devices = bin.ToList();
                largest = Math.Max(largest, devices.Count);
                for (var a = 0; a < devices.Count; a++)
                {
                    for (var b = a + 1; b < devices.Count; b++)
                    {
                        var apart = Math.Abs(devices[a].X - devices[b].X) >= 2 * HalfDevice
                            || Math.Abs(devices[a].Y - devices[b].Y) >= 2 * HalfDevice
                            || Math.Abs(devices[a].Z - devices[b].Z) >= 3.5;
                        Assert.True(apart, $"{devices[a]} overlaps {devices[b]}");
                    }
                }
            }
        }

        Assert.Equal(HandlerMechanics.BinCapacity, largest);
    }

    [Fact]
    public void Dropped_devices_end_up_on_the_deck_at_separate_places()
    {
        // A drop risk above the normal hold vacuum makes a healthy machine lose devices on every leg of the cycle.
        var engine = EngineTestHelpers.NewEngine(3, o => o.DropRiskKpa = 75);
        var spots = new HashSet<double>();
        for (var i = 0; i < 3000; i++)
        {
            engine.Tick();
            var dropped = engine.GetSnapshot().Devices.Where(d => d.Location == DeviceLocation.Dropped).ToList();
            Assert.Equal(dropped.Count, dropped.Select(d => (d.X, d.Y)).Distinct().Count());

            // Everything but the device that is falling right now lies on the deck.
            var falling = engine.GetSnapshot().Motion[^1].Device?.Id;
            foreach (var d in dropped.Where(d => d.Id != falling))
            {
                Assert.Equal(HandlerMechanics.DeckZ + HandlerMechanics.DeviceRest, d.Z, 1);
                spots.Add(d.X);
            }
        }

        Assert.Equal([148, 388, 603], spots.Order());
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak, RecoveryAction.ReplaceVacuumCup)]
    [InlineData(FaultType.AxisDrift, RecoveryAction.RecalibrateAxis)]
    [InlineData(FaultType.VisionTimeout, RecoveryAction.RestartVisionSystem)]
    public void After_a_fault_the_arm_rises_before_it_travels_and_no_device_stays_in_the_air(FaultType type, RecoveryAction action)
    {
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var engine = Started(seed);
            for (ulong i = 0; i < 100 + (seed * 9); i++)
            {
                engine.Tick();
            }

            engine.InjectFault(type);
            EngineTestHelpers.RunUntil(engine, e => e.State == MachineState.Faulted, 200);
            for (var i = 0; i < 10; i++)
            {
                engine.Tick();
            }

            var held = engine.GetSnapshot().Motion[^1].Device;
            if (held is { Location: DeviceLocation.Gate })
            {
                Assert.True(held.Z > HandlerMechanics.GatePivotZ || held.Tilt == 0, "a device that left the gate has landed");
            }

            engine.BeginRecovery(RecoveryPolicy.Authorize("P-1", action, "operator", EngineTestHelpers.Epoch));
            var from = engine.GetSnapshot().Motion[^1];
            while (engine.State == MachineState.Recovering)
            {
                var m = Tick(engine);
                Assert.True(m.ArmZ < 0.01 || Math.Abs(m.ArmX - from.ArmX) < 0.01, $"arm moved sideways at Z {m.ArmZ}");
            }

            var end = engine.GetSnapshot().Motion[^1];
            Assert.Equal(0, end.ContactorSlide);
            Assert.Equal(0, end.ContactorPress);
        }
    }

    [Fact]
    public void A_snapshot_carries_every_tick_since_the_previous_one()
    {
        var engine = Started();
        for (var i = 0; i < 20; i++)
        {
            engine.Tick();
        }

        var sent = engine.GetSnapshot().Sequence;
        for (var i = 0; i < 8; i++)
        {
            engine.Tick();
        }

        var motion = engine.GetSnapshot(sent).Motion;
        Assert.Equal(8, motion.Count);
        Assert.Equal(engine.SimTime, motion[^1].T, 3);
        Assert.Single(engine.GetSnapshot().Motion);

        engine.Reset();
        Assert.Equal(0, Assert.Single(engine.GetSnapshot(sent).Motion).T);
    }
}
