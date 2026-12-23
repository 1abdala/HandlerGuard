using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Monitoring;
using HandlerGuard.Core.Recovery;
using HandlerGuard.Core.Simulation;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Monitoring;

public class IncidentTrackerTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = Epoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock _clock = new();

    private IncidentTracker NewTracker(SimulationEngine engine) =>
        new(new AnomalyDetector(engine.Options, 2), new IncidentTrackerSettings(2, 15, TimeSpan.FromMinutes(5)), _clock);

    /// <summary>Feeds the tracker the way the application does (ten snapshots per second).</summary>
    private static List<IncidentChange> Watch(SimulationEngine engine, IncidentTracker tracker, double seconds)
    {
        var changes = new List<IncidentChange>();
        for (var i = 0; i < seconds * 10; i++)
        {
            Run(engine, 0.1);
            if (tracker.Observe(engine.GetSnapshot()) is { } c)
            {
                changes.Add(c);
            }
        }

        return changes;
    }

    private static void Recover(SimulationEngine engine, IncidentTracker tracker, RecoveryAction action)
    {
        engine.BeginRecovery(RecoveryPolicy.Authorize("1", action, "tester", Epoch));
        Watch(engine, tracker, 10);
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak)]
    [InlineData(FaultType.AxisDrift)]
    [InlineData(FaultType.VisionTimeout)]
    public void Every_fault_becomes_exactly_one_incident_however_many_alarms_it_raises(FaultType type)
    {
        for (ulong seed = 1; seed <= 6; seed++)
        {
            var engine = NewEngine(seed);
            var tracker = NewTracker(engine);
            Assert.Empty(Watch(engine, tracker, 30));
            engine.InjectFault(type);

            var changes = Watch(engine, tracker, 120);

            Assert.Equal(MachineState.Faulted, engine.State);
            Assert.Single(changes, c => c.Kind == IncidentChangeKind.Opened);
            Assert.True(changes.Count(c => c.Kind == IncidentChangeKind.Escalated) <= 1);
            Assert.DoesNotContain(changes, c => c.Kind == IncidentChangeKind.Closed);
            Assert.Equal(IncidentSeverity.Fault, changes[^1].Severity);
        }
    }

    [Fact]
    public void A_healthy_machine_never_opens_an_incident()
    {
        for (ulong seed = 1; seed <= 20; seed++)
        {
            var engine = NewEngine(seed);
            Assert.Empty(Watch(engine, NewTracker(engine), 300));
        }
    }

    [Fact]
    public void A_warning_that_passes_closes_by_itself_and_counts_repeated_alarms()
    {
        var engine = NewEngine(3);
        var tracker = NewTracker(engine);
        Run(engine, 30);
        var normal = engine.GetSnapshot();
        var alarm = new AlarmInfo(1, "VAC_LOW", AlarmSeverity.Warning, ComponentId.PickArm, "low", 0, Epoch, true, null, null, null);
        MachineSnapshot At(double t, bool on) => normal with { SimTime = t, ActiveAlarms = on ? [alarm] : [] };

        Assert.Null(tracker.Observe(At(100, true)));
        Assert.Null(tracker.Observe(At(101, false))); // shorter than the confirmation time: ignored
        Assert.Null(tracker.Observe(At(110, true)));
        Assert.Equal(IncidentChangeKind.Opened, tracker.Observe(At(112, true))!.Kind);
        Assert.Null(tracker.Observe(At(113, true))); // still the same alarm
        Assert.Null(tracker.Observe(At(114, false)));
        var again = tracker.Observe(At(115, true));
        Assert.Equal(IncidentChangeKind.Updated, again!.Kind);
        Assert.Equal(2, Assert.Single(again.Signals).Count);
        Assert.Null(tracker.Observe(At(120, false)));
        Assert.Equal(IncidentChangeKind.Closed, tracker.Observe(At(135, false))!.Kind);

        // Cooldown: the same place stays quiet, then may report again even though the alarm was on all the time.
        Assert.Null(tracker.Observe(At(140, true)));
        Assert.Null(tracker.Observe(At(150, true)));
        _clock.Now += TimeSpan.FromMinutes(6);
        Assert.Null(tracker.Observe(At(151, true)));
        Assert.Equal(IncidentChangeKind.Opened, tracker.Observe(At(154, true))!.Kind);
    }

    [Fact]
    public void After_a_recovery_warnings_from_the_same_place_are_quiet_but_a_new_machine_fault_is_not()
    {
        var engine = NewEngine(5);
        var tracker = NewTracker(engine);
        Watch(engine, tracker, 30);
        engine.InjectFault(FaultType.VacuumLeak);
        Watch(engine, tracker, 90);
        Recover(engine, tracker, RecoveryAction.ReplaceVacuumCup);
        Assert.Equal(IncidentChangeKind.Closed, tracker.Recovered()!.Kind);
        Assert.Empty(Watch(engine, tracker, 60));

        engine.InjectFault(FaultType.VacuumLeak);
        var changes = Watch(engine, tracker, 90);

        Assert.Equal(IncidentSeverity.Fault, Assert.Single(changes, c => c.Kind == IncidentChangeKind.Opened).Severity);
        Assert.DoesNotContain(changes, c => c.Kind == IncidentChangeKind.Escalated);
    }

    [Fact]
    public void A_different_component_opens_an_incident_during_the_cooldown_and_a_reset_ends_the_cooldown()
    {
        var engine = NewEngine(6);
        var tracker = NewTracker(engine);
        Watch(engine, tracker, 30);
        engine.InjectFault(FaultType.VacuumLeak);
        Watch(engine, tracker, 90);
        Recover(engine, tracker, RecoveryAction.ReplaceVacuumCup);
        tracker.Recovered();

        engine.InjectFault(FaultType.AxisDrift);
        var changes = Watch(engine, tracker, 90);
        Assert.Equal(IncidentSeverity.Warning, changes.First(c => c.Kind == IncidentChangeKind.Opened).Severity);

        engine.Reset();
        Assert.Equal(IncidentChangeKind.Closed, tracker.SimulationReset()!.Kind);
        engine.Start();
        Assert.Empty(Watch(engine, tracker, 20));
        engine.InjectFault(FaultType.AxisDrift);
        Assert.Equal(IncidentSeverity.Warning, Watch(engine, tracker, 60).First(c => c.Kind == IncidentChangeKind.Opened).Severity);
    }

    [Fact]
    public void Telemetry_outside_its_limits_is_noticed_even_if_no_alarm_was_raised()
    {
        var engine = NewEngine(7);
        Run(engine, 30);
        var s = engine.GetSnapshot();
        var hot = s with { ActiveAlarms = [], Telemetry = s.Telemetry with { TemperatureC = 60 } };
        var detector = new AnomalyDetector(engine.Options, 2);

        Assert.Empty(detector.Evaluate(hot));
        var signal = Assert.Single(detector.Evaluate(hot with { SimTime = s.SimTime + 2 }));

        Assert.Equal((AnomalyDetector.SourceTelemetry, "temperature_c"), (signal.Source, signal.Code));
    }
}
