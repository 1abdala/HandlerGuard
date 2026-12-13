using HandlerGuard.Core.Common;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Recovery;
using HandlerGuard.Core.Simulation;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Simulation;

/// <summary>
/// Operator-command fuzzing: random (seeded, so reproducible) sequences of start/pause/reset/inject/recover/speed
/// commands interleaved with simulated time. Commands may be refused with a DomainException; anything else is a bug.
/// After every step the engine must still satisfy its invariants.
/// </summary>
public class EngineFuzzTests
{
    private static readonly RecoveryAction[] Actions = Enum.GetValues<RecoveryAction>();
    private static readonly FaultType[] Faults = Enum.GetValues<FaultType>();

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Random_operator_command_sequences_never_break_engine_invariants(ulong seed)
    {
        var engine = NewEngine(seed, start: false);
        var rnd = new Random((int)seed);
        double lastSim = 0;
        var lastSession = engine.SessionNumber;

        for (var step = 0; step < 400; step++)
        {
            Command(engine, rnd, step);
            Run(engine, rnd.Next(0, 160) / 10.0); // 0–16 s of simulated time

            var snap = engine.GetSnapshot();
            var context = $"seed {seed}, step {step}, state {snap.State}, mode {snap.Mode}";

            if (snap.SessionNumber == lastSession)
            {
                Assert.True(snap.SimTime >= lastSim - 1e-9, $"sim time went backwards ({context})");
            }

            lastSession = snap.SessionNumber;
            lastSim = snap.SimTime;

            if (snap.State == MachineState.Faulted)
            {
                Assert.Contains(snap.ActiveAlarms, a => a.Severity == AlarmSeverity.Fault);
            }

            if (snap.State is MachineState.Idle or MachineState.Loading or MachineState.Picking or MachineState.Moving or MachineState.Testing or MachineState.Sorting)
            {
                Assert.DoesNotContain(snap.ActiveAlarms, a => a.Severity == AlarmSeverity.Fault);
            }

            Assert.Equal(snap.Counters.Processed, snap.Counters.Passed + snap.Counters.Failed);
            Assert.InRange(snap.Devices.Count, 0, 60);
            Assert.InRange(snap.Tray.Remaining, 0, snap.Tray.Capacity);
            Assert.InRange(engine.Events.Count, 0, 5000);
            Assert.InRange(engine.RecentTelemetry.Count, 0, 6000);
            Assert.InRange(snap.Telemetry.AvailabilityPct, 0, 100.0001);
            Assert.InRange(snap.Telemetry.PickSuccessRatePct, 0, 100.0001);
            Assert.False(double.IsNaN(snap.Telemetry.VacuumKpa) || double.IsNaN(snap.Telemetry.MotorCurrentA) || double.IsNaN(snap.Telemetry.PositioningErrorUm), $"NaN telemetry ({context})");
            Assert.InRange(snap.Arm.X, -50, 800);
        }
    }

    public static IEnumerable<object[]> Seeds() => Enumerable.Range(1, 120).Select(i => new object[] { (ulong)i });

    private static void Command(SimulationEngine engine, Random rnd, int step)
    {
        try
        {
            switch (rnd.Next(0, 12))
            {
                case 0: engine.Start(); break;
                case 1: engine.Pause(); break;
                case 2: engine.Resume(); break;
                case 3 when rnd.Next(0, 6) == 0: engine.Reset(); break;
                case 4: engine.RequestIdle(); break;
                case 5 or 6: engine.InjectFault(Faults[rnd.Next(Faults.Length)], rnd.Next(0, 2) == 0); break;
                case 7: engine.ClearInjectedFault(); break;
                case 8: engine.SetSpeed(new[] { 0.25, 1, 2, 4, 8, 9, -1, double.NaN }[rnd.Next(0, 8)]); break;
                default:
                    engine.BeginRecovery(RecoveryPolicy.Authorize($"fuzz-{step}", Actions[rnd.Next(Actions.Length)], "fuzzer", Epoch));
                    break;
            }
        }
        catch (DomainException)
        {
            // Refusing an invalid command is the expected behaviour.
        }
    }
}
