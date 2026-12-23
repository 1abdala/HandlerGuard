using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Tests.Diagnostics;

namespace HandlerGuard.Tests.Monitoring;

public class ModelDiagnosisParserTests
{
    private static IReadOnlyList<ToolCallRecord> Calls()
    {
        var data = new EngineDiagnosticDataSource(new EngineAccessor(DiagnosticTestKit.Faulted(2, FaultType.VacuumLeak)));
        var tools = DiagnosticTestKit.Toolbox(data);
        tools.GetAlarmHistory();
        tools.CompareWithBaseline("vacuum_hold_kpa");
        return tools.Calls;
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("The vacuum cup is leaking.")]
    [InlineData("[]")]
    [InlineData("{\"cause\":")]
    [InlineData("{\"cause\":\"broken_motor\",\"confidence\":\"high\",\"evidence\":[\"VAC_LOW\"],\"suggestedAction\":\"ReplaceVacuumCup\"}")]
    [InlineData("{\"cause\":\"vacuum_leak_pick_arm\",\"confidence\":\"high\",\"evidence\":[\"VAC_LOW\"],\"suggestedAction\":\"FormatDisk\"}")]
    [InlineData("{\"cause\":\"vacuum_leak_pick_arm\",\"confidence\":99,\"evidence\":[\"VAC_LOW\"],\"suggestedAction\":\"ReplaceVacuumCup\"}")]
    [InlineData("{\"cause\":\"vacuum_leak_pick_arm\",\"confidence\":\"high\",\"evidence\":[],\"suggestedAction\":\"ReplaceVacuumCup\"}")]
    [InlineData("{\"cause\":\"vacuum_leak_pick_arm\",\"confidence\":\"high\",\"evidence\":\"VAC_LOW\",\"suggestedAction\":\"ReplaceVacuumCup\"}")]
    public void Anything_but_a_complete_answer_from_the_allowed_values_is_invalid(string? text)
    {
        var d = ModelDiagnosisParser.Parse(text, Calls());

        Assert.Equal(ModelDiagnosisStatus.Invalid, d.Status);
        Assert.Null(d.Cause);
        Assert.NotNull(d.Note);
    }

    [Fact]
    public void Invented_numbers_codes_and_claims_are_removed_and_reported()
    {
        var d = ModelDiagnosisParser.Parse(ModelScript.Json("vacuum_leak_pick_arm", "ReplaceVacuumCup", "VAC_LOW is active; the baseline is 70 kPa.", "Pressure fell to 13.37 kPa.", "VAC_COLLAPSE was raised.", "I replaced the cup."), Calls());

        Assert.Equal(ModelDiagnosisStatus.Completed, d.Status);
        Assert.Equal("VAC_LOW is active; the baseline is 70 kPa.", Assert.Single(d.Evidence!));
        Assert.StartsWith("3 evidence item(s) removed", d.Note);
    }

    [Fact]
    public void A_cause_whose_evidence_is_all_invented_is_invalid() =>
        Assert.Equal(ModelDiagnosisStatus.Invalid, ModelDiagnosisParser.Parse(ModelScript.Json("axis_positioning_drift", "RecalibrateAxis", "Error reached 913 µm."), Calls()).Status);

    [Fact]
    public void Evidence_without_any_tool_call_is_not_evidence() =>
        Assert.Equal(ModelDiagnosisStatus.Invalid, ModelDiagnosisParser.Parse(ModelScript.Json("vacuum_leak_pick_arm", "ReplaceVacuumCup", "The cup leaks."), []).Status);

    [Fact]
    public void Unknown_is_a_valid_answer_and_never_carries_a_repair()
    {
        var d = ModelDiagnosisParser.Parse("<think>hmm {x}</think>\n```json\n" + ModelScript.Json("unknown", "ReplaceVacuumCup") + "\n```", Calls());

        Assert.Equal((ModelDiagnosisStatus.Completed, "unknown", "ManualInspection"), (d.Status, d.Cause, d.SuggestedAction));
    }

    [Theory]
    [InlineData("a", "Fix", "a", "Fix", DiagnosisComparison.Agree, false)]
    [InlineData("a", "Fix", "b", "Other", DiagnosisComparison.Disagree, true)]
    [InlineData("a", "Fix", "a", "Other", DiagnosisComparison.Disagree, true)]
    [InlineData("a", "Fix", "unknown", "ManualInspection", DiagnosisComparison.ModelUnsure, false)]
    [InlineData("undetermined", null, "a", "Fix", DiagnosisComparison.Disagree, true)]
    [InlineData("undetermined", null, "unknown", "ManualInspection", DiagnosisComparison.ModelUnsure, true)]
    public void Both_the_cause_and_the_fix_must_match_to_agree(string ruleCause, string? ruleAction, string cause, string action, DiagnosisComparison expected, bool review)
    {
        var c = DiagnosisComparer.Compare(ruleCause, ruleAction, new ModelDiagnosis(ModelDiagnosisStatus.Completed, Cause: cause, SuggestedAction: action));

        Assert.Equal(expected, c);
        Assert.Equal(review, DiagnosisComparer.NeedsReview(c, ruleCause));
    }
}
