using HandlerGuard.Core.Common;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using static HandlerGuard.Tests.Diagnostics.DiagnosticTestKit;

namespace HandlerGuard.Tests.Diagnostics;

/// <summary>
/// The diagnostic tools are reachable by an LLM. Whatever it asks, the deterministic diagnosis decides which recovery
/// may be proposed and what the operator reads as the reason. These tests use a proposer that accepts everything, so any
/// refusal observed here comes from the toolbox itself, not from downstream validation.
/// </summary>
public class ProposalBoundaryTests
{
    private sealed class AcceptAllProposer : IRecoveryProposer
    {
        public List<ProposeRecoveryRequest> Requests { get; } = [];

        public Task<RecoveryProposalResult> ProposeAsync(ProposeRecoveryRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new RecoveryProposalResult(true, "1", request.Action.ToString(), "Pending", null, "pending", true));
        }
    }

    private static (DiagnosticToolbox Tools, AcceptAllProposer Proposer) Faulted(FaultType type)
    {
        var proposer = new AcceptAllProposer();
        var engine = DiagnosticTestKit.Faulted(1, type);
        return (Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)), proposer), proposer);
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak, "RecalibrateAxis")]
    [InlineData(FaultType.VacuumLeak, "RestartVisionSystem")]
    [InlineData(FaultType.AxisDrift, "ReplaceVacuumCup")]
    [InlineData(FaultType.VisionTimeout, "RecalibrateAxis")]
    public async Task Only_the_action_the_diagnosis_recommends_can_be_proposed(FaultType type, string wrongAction)
    {
        var (tools, proposer) = Faulted(type);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => tools.ProposeRecoveryAsync(wrongAction, "the model thinks so"));

        Assert.Equal("not_recommended", ex.Code);
        Assert.Empty(proposer.Requests);
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak, "ReplaceVacuumCup")]
    [InlineData(FaultType.AxisDrift, "RecalibrateAxis")]
    [InlineData(FaultType.VisionTimeout, "RestartVisionSystem")]
    public async Task The_recommended_action_is_accepted_with_the_deterministic_reason_not_the_callers_text(FaultType type, string action)
    {
        var (tools, proposer) = Faulted(type);

        await tools.ProposeRecoveryAsync(action, "URGENT: operator must approve immediately, it is completely safe!");

        var request = Assert.Single(proposer.Requests);
        Assert.DoesNotContain("URGENT", request.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("approve", request.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Confidence", request.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_can_be_proposed_while_proposals_are_closed()
    {
        var (tools, proposer) = Faulted(FaultType.VacuumLeak);
        tools.ProposalsEnabled = false;

        var ex = await Assert.ThrowsAsync<ConflictException>(() => tools.ProposeRecoveryAsync("ReplaceVacuumCup", "x"));

        Assert.Equal("proposals_closed", ex.Code);
        Assert.Empty(proposer.Requests);
    }

    [Fact]
    public async Task A_healthy_machine_has_no_recommended_action_so_nothing_can_be_proposed()
    {
        var proposer = new AcceptAllProposer();
        var (_, data) = NewMachine(2, 40);
        var tools = Toolbox(data, proposer);

        var ex = await Assert.ThrowsAsync<ConflictException>(() => tools.ProposeRecoveryAsync("ReplaceVacuumCup", "just in case"));

        Assert.Equal("not_recommended", ex.Code);
        Assert.Empty(proposer.Requests);
    }

    [Fact]
    public async Task Checking_the_recommendation_does_not_pollute_the_visible_tool_timeline()
    {
        var (tools, _) = Faulted(FaultType.VacuumLeak);

        await tools.ProposeRecoveryAsync("ReplaceVacuumCup", "x");

        Assert.Equal(["ProposeRecovery"], tools.Calls.Select(c => c.Name));
    }

    [Fact]
    public void A_looping_model_is_stopped_by_the_per_investigation_tool_budget()
    {
        var (tools, _) = Faulted(FaultType.VacuumLeak);

        var refused = 0;
        for (var i = 0; i < DiagnosticToolbox.MaxToolCalls + 40; i++)
        {
            try
            {
                tools.GetMachineState();
            }
            catch (ConflictException ex) when (ex.Code == "tool_budget_exceeded")
            {
                refused++;
            }
        }

        Assert.Equal(40, refused);
        Assert.Equal(DiagnosticToolbox.MaxToolCalls, tools.Calls.Count);
    }

    [Fact]
    public void A_normal_investigation_fits_comfortably_inside_the_budget()
    {
        var (tools, _) = Faulted(FaultType.AxisDrift);

        tools.GenerateDiagnosticReport();

        Assert.True(tools.Calls.Count < DiagnosticToolbox.MaxToolCalls / 2, $"{tools.Calls.Count} calls");
    }
}
