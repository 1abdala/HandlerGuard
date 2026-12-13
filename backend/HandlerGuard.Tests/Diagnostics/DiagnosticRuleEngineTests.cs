using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;
using static HandlerGuard.Tests.Diagnostics.DiagnosticTestKit;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Diagnostics;

public class DiagnosticRuleEngineTests
{
    public static IEnumerable<object[]> FaultsAndSeeds() =>
        from type in Enum.GetValues<FaultType>()
        from seed in new ulong[] { 1, 2, 3, 4, 5, 6 }
        select new object[] { type, seed };

    [Theory]
    [MemberData(nameof(FaultsAndSeeds))]
    public void A_faulted_machine_is_diagnosed_with_the_expected_root_cause_and_recovery(FaultType type, ulong seed)
    {
        var engine = Faulted(seed, type);
        var report = Diagnose(new EngineDiagnosticDataSource(new EngineAccessor(engine)));

        var expected = FaultCatalog.Get(type);
        Assert.Equal(DiagnosticVerdict.FaultIdentified, report.Verdict);
        Assert.Equal(expected.ExpectedRootCause, report.RootCauseKey);
        Assert.Equal(expected.AffectedComponent, report.AffectedComponent);
        Assert.Equal(expected.RecoveryAction, report.RecommendedRecovery);
        Assert.True(report.Confidence >= 0.8, $"confidence {report.Confidence}");
        Assert.Equal(ConfidenceLevel.High, report.ConfidenceLevel);
        Assert.Equal(1, report.Hypotheses.Count(h => h.Qualified));
        Assert.Contains(report.Evidence, e => e.Supports == "supports");
        Assert.Contains(report.Evidence, e => e.Supports == "ruled_out");
        Assert.NotEmpty(report.RelevantAlarms);
        Assert.NotEmpty(report.RecommendedActions);
        Assert.Contains("halted", report.OperationalImpact, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(FaultsAndSeeds))]
    public void An_early_warning_is_identified_before_the_machine_faults_without_recommending_a_recovery_yet(FaultType type, ulong seed)
    {
        var (engine, data) = NewMachine(seed);
        engine.InjectFault(type);
        RunUntil(engine, e => e.ActiveAlarms.Count > 0, 60, "first warning");
        Run(engine, 3);
        if (engine.State == MachineState.Faulted)
        {
            return; // vision timeouts can go from warning to fault within a few seconds; covered by the faulted theory
        }

        var report = Diagnose(data);

        Assert.Equal(FaultCatalog.Get(type).ExpectedRootCause, report.RootCauseKey);
        Assert.Equal(DiagnosticVerdict.EarlyWarning, report.Verdict);
        Assert.Contains(report.Limitations, l => l.Contains("not faulted yet", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Healthy_operation_never_produces_a_false_positive_at_any_time(ulong seed)
    {
        var (engine, data) = NewMachine(seed, 25);
        for (var i = 0; i < 12; i++)
        {
            Run(engine, 17);
            var report = Diagnose(data);

            Assert.Equal(DiagnosticVerdict.NoFaultDetected, report.Verdict);
            Assert.Equal(DiagnosticRuleEngine.NoFault, report.RootCauseKey);
            Assert.Null(report.RecommendedRecovery);
            Assert.DoesNotContain(report.Hypotheses, h => h.Qualified);
        }
    }

    [Fact]
    public void With_too_little_data_the_report_says_the_evidence_is_insufficient()
    {
        var (_, data) = NewMachine(1, 0.5);
        var stopped = new EngineDiagnosticDataSource(new EngineAccessor(NewEngine(start: false)));

        foreach (var d in new[] { data, stopped })
        {
            var report = Diagnose(d);

            Assert.Equal(DiagnosticVerdict.InsufficientEvidence, report.Verdict);
            Assert.True(report.Confidence <= 0.3);
            Assert.Null(report.RecommendedRecovery);
            Assert.NotEmpty(report.Limitations);
        }
    }

    [Fact]
    public void Diagnosis_does_not_depend_on_the_ground_truth_it_is_not_given()
    {
        // Same observable symptoms ⇒ same diagnosis, whatever the bench flag said about recovery behaviour.
        var a = Diagnose(new EngineDiagnosticDataSource(new EngineAccessor(Faulted(4, FaultType.VacuumLeak))));
        var (engine, _) = NewMachine(4);
        engine.InjectFault(FaultType.VacuumLeak, recoveryFailsOnce: true);
        RunUntil(engine, e => e.State == MachineState.Faulted, 90);
        var b = Diagnose(new EngineDiagnosticDataSource(new EngineAccessor(engine)));

        Assert.Equal(a.RootCauseKey, b.RootCauseKey);
        Assert.Equal(a.Verdict, b.Verdict);
    }

    [Theory]
    [MemberData(nameof(FaultsAndSeeds))]
    public void The_explanation_only_uses_numbers_and_alarm_codes_found_in_the_tool_evidence(FaultType type, ulong seed)
    {
        var engine = Faulted(seed, type);
        var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)));
        var report = tools.GenerateDiagnosticReport();

        var numbers = tools.Calls.Where(c => c.Result is not null)
            .SelectMany(c => System.Text.RegularExpressions.Regex.Matches(
                System.Text.RegularExpressions.Regex.Replace(System.Text.Json.JsonSerializer.Serialize(c.Result, HandlerGuard.Infrastructure.Services.Json.Options), @"\d{4}-\d{2}-\d{2}T[\d:.+\-Z]+", " "),
                @"(?<![\w.])-?\d+(?:\.\d+)?").Select(m => double.Parse(m.Value, System.Globalization.CultureInfo.InvariantCulture)))
            .ToList();
        var codes = engine.Alarms.Select(a => a.Code).Concat(["VAC_LOW"]).ToList();

        var grounding = GroundingValidator.Validate(report.Explanation, numbers, codes);

        Assert.True(grounding.IsGrounded, grounding.Describe() + " :: " + report.Explanation);
    }

    [Fact]
    public void Report_numbers_match_the_telemetry_the_simulator_actually_produced()
    {
        var engine = Faulted(2, FaultType.AxisDrift);
        var report = Diagnose(new EngineDiagnosticDataSource(new EngineAccessor(engine)));

        var positioning = report.Evidence.First(e => e.Metric == DiagnosticMetrics.PositioningError && e.Value is not null);
        var anchor = engine.Events.Last(e => e.Type == EventType.MachineFaulted).SimTime;
        var recent = engine.RecentTelemetry.Where(s => s.SimTime <= anchor).TakeLast(5).Average(s => s.PositioningErrorUm);

        Assert.InRange(positioning.Value!.Value, recent - 0.5, recent + 0.5);
        Assert.True(positioning.Value > engine.Options.PositioningFaultUm - 1);
    }
}

public class GroundingValidatorTests
{
    private static readonly double[] Evidence = [41.6, 70, -1.52, 3, 55, 40];
    private static readonly string[] Codes = ["VAC_LOW", "PICK_FAIL_REPEAT"];

    [Fact]
    public void Text_using_only_evidence_values_is_grounded()
    {
        var r = GroundingValidator.Validate("Hold vacuum fell to 41.6 kPa (baseline 70 kPa) at -1.52 kPa/s; VAC_LOW and PICK_FAIL_REPEAT are active after 3 failures.", Evidence, Codes);

        Assert.True(r.IsGrounded, r.Describe());
    }

    [Theory]
    [InlineData("Hold vacuum fell to 83.7 kPa.")]
    [InlineData("It has been failing for 14 minutes.")]
    [InlineData("Alarm VAC_COLLAPSE is active.")]
    public void Invented_numbers_or_alarm_codes_are_rejected(string text)
    {
        Assert.False(GroundingValidator.Validate(text, Evidence, Codes).IsGrounded);
    }

    [Fact]
    public void Rounded_integers_are_tolerated_but_unrelated_ones_are_not()
    {
        Assert.True(GroundingValidator.Validate("Vacuum is about 42 kPa.", Evidence, Codes).IsGrounded);
        Assert.False(GroundingValidator.Validate("Vacuum is about 47 kPa.", Evidence, Codes).IsGrounded);
    }

    [Fact]
    public void Device_ids_and_tiny_counts_do_not_trigger_false_rejections()
    {
        Assert.True(GroundingValidator.Validate("Device D-0004 is held; 1 device is affected, 2 alarms active.", Evidence, Codes).IsGrounded);
    }

    [Fact]
    public void Sign_is_ignored_so_a_falling_trend_can_be_written_as_a_positive_rate()
    {
        Assert.True(GroundingValidator.Validate("It is falling at 1.52 kPa/s.", Evidence, Codes).IsGrounded);
    }
}
