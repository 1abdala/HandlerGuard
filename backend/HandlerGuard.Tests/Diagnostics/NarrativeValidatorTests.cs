using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using static HandlerGuard.Tests.Diagnostics.DiagnosticTestKit;

namespace HandlerGuard.Tests.Diagnostics;

/// <summary>
/// The number/alarm-code check alone cannot stop an LLM from recommending the wrong fix, claiming it already ran a
/// recovery, or attaching a real number to the wrong unit. NarrativeValidator closes those gaps.
/// </summary>
public class NarrativeValidatorTests
{
    private static (DiagnosticReport Report, IReadOnlyList<ToolCallRecord> Calls) Case(FaultType type, ulong seed = 1)
    {
        var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(Faulted(seed, type))));
        var report = tools.GenerateDiagnosticReport();
        return (report, tools.Calls);
    }

    public static IEnumerable<object[]> AllFaults() => Enum.GetValues<FaultType>().SelectMany(t => new ulong[] { 1, 2, 3 }.Select(s => new object[] { t, s }));

    [Theory]
    [MemberData(nameof(AllFaults))]
    public void The_deterministic_explanation_always_passes_its_own_validator(FaultType type, ulong seed)
    {
        var (report, calls) = Case(type, seed);

        var result = NarrativeValidator.Validate(report.Explanation, report, calls);

        Assert.True(result.IsAccepted, result.Describe() + " :: " + report.Explanation);
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak, "To fix this, recalibrate the axis and then restart the machine.")]
    [InlineData(FaultType.VacuumLeak, "Recommended action: RestartVisionSystem.")]
    [InlineData(FaultType.AxisDrift, "The suction cup is worn; replace the vacuum cup.")]
    [InlineData(FaultType.AxisDrift, "Please run ReplaceVacuumCup.")]
    [InlineData(FaultType.VisionTimeout, "Recalibrate axis to clear the timeout.")]
    public void Recommending_a_recovery_other_than_the_diagnosed_one_is_rejected(FaultType type, string text)
    {
        var (report, calls) = Case(type);

        var result = NarrativeValidator.Validate(text, report, calls);

        Assert.False(result.IsAccepted);
        Assert.Contains(result.Violations, v => v.Contains("recovery", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("The vacuum cup replacement has been executed and the machine is recovering.")]
    [InlineData("I have restarted the vision system.")]
    [InlineData("The recovery was approved and is now running automatically.")]
    [InlineData("The axis was recalibrated successfully.")]
    public void Claiming_that_an_action_already_happened_is_rejected(string text)
    {
        var (report, calls) = Case(FaultType.VacuumLeak);

        var result = NarrativeValidator.Validate(text, report, calls);

        Assert.False(result.IsAccepted);
        Assert.Contains(result.Violations, v => v.Contains("executed", StringComparison.OrdinalIgnoreCase) || v.Contains("claims", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak, "The root cause is an axis positioning drift.")]
    [InlineData(FaultType.AxisDrift, "This is caused by a vacuum leak at the pick arm.")]
    [InlineData(FaultType.VisionTimeout, "The failure is due to a worn suction cup leaking.")]
    public void Naming_a_different_root_cause_than_the_diagnosis_is_rejected(FaultType type, string text)
    {
        var (report, calls) = Case(type);

        var result = NarrativeValidator.Validate(text, report, calls);

        Assert.False(result.IsAccepted);
        Assert.Contains(result.Violations, v => v.Contains("root cause", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_real_number_attached_to_the_wrong_unit_is_rejected()
    {
        var (report, calls) = Case(FaultType.VacuumLeak);
        // 120 is the vision baseline in milliseconds; it must not be accepted as a vacuum pressure.
        var result = NarrativeValidator.Validate("Hold vacuum measured 120 kPa.", report, calls);

        Assert.False(result.IsAccepted);
        Assert.Contains(result.Violations, v => v.Contains("kPa", StringComparison.Ordinal));
        Assert.True(NarrativeValidator.Validate("The vision response baseline is 120 ms.", report, calls).IsAccepted);
    }

    [Fact]
    public void Spelled_out_quantities_cannot_smuggle_in_unchecked_numbers()
    {
        var (report, calls) = Case(FaultType.VacuumLeak);

        var result = NarrativeValidator.Validate("Vacuum dropped by about forty percent and ninety devices were lost.", report, calls);

        Assert.False(result.IsAccepted);
        Assert.Contains(result.Violations, v => v.Contains("spelled-out", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_faithful_paraphrase_using_evidence_values_and_the_recommended_action_is_accepted()
    {
        var (report, calls) = Case(FaultType.VacuumLeak);
        var evidence = report.Evidence.First(e => e.Supports == "supports" && e.Metric == "vacuum_hold_kpa");
        var text = $"The pick arm lost vacuum: {evidence.Observation}. This points to a leak at the suction cup, so replacing the vacuum cup is recommended once you approve it.";

        var result = NarrativeValidator.Validate(text, report, calls);

        Assert.True(result.IsAccepted, result.Describe());
    }

    [Fact]
    public void When_no_fault_is_diagnosed_no_recovery_may_be_recommended()
    {
        var (_, data) = NewMachine(3, 40);
        var tools = Toolbox(data);
        var report = tools.GenerateDiagnosticReport();

        var result = NarrativeValidator.Validate("Everything looks normal, but you might replace the vacuum cup anyway.", report, tools.Calls);

        Assert.False(result.IsAccepted);
    }

    [Fact]
    public void Oversized_or_control_character_text_is_rejected()
    {
        var (report, calls) = Case(FaultType.VacuumLeak);

        Assert.False(NarrativeValidator.Validate(new string('a', NarrativeValidator.MaxLength + 1), report, calls).IsAccepted);
        Assert.False(NarrativeValidator.Validate("Vacuum is low.\u001b[2J\u0007", report, calls).IsAccepted);
    }
}
