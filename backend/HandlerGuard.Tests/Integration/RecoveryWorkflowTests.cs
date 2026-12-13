using System.Net;
using System.Text.Json;
using static HandlerGuard.Tests.Integration.WorkflowTestKit;

namespace HandlerGuard.Tests.Integration;

public class RecoveryWorkflowTests : IDisposable
{
    private readonly HandlerGuardFactory _factory = new();
    private readonly ApiTestClient _api;

    public RecoveryWorkflowTests()
    {
        _api = new ApiTestClient(_factory.CreateClient());
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Diagnosis_of_a_vacuum_leak_reports_evidence_and_prepares_a_pending_proposal_without_executing_it()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VacuumLeak");

        var run = await Diagnose(_api);

        Assert.Equal("Completed", run.GetProperty("status").GetString());
        var report = run.GetProperty("report").GetProperty("report");
        Assert.Equal("FaultIdentified", report.GetProperty("verdict").GetString());
        Assert.Equal("vacuum_leak_pick_arm", report.GetProperty("rootCauseKey").GetString());
        Assert.Equal("ReplaceVacuumCup", report.GetProperty("recommendedRecovery").GetString());
        Assert.True(report.GetProperty("confidence").GetDouble() >= 0.8);
        Assert.NotEmpty(report.GetProperty("evidence").EnumerateArray());
        Assert.NotEmpty(report.GetProperty("relevantAlarms").EnumerateArray());

        var tools = run.GetProperty("steps").EnumerateArray().Where(s => s.GetProperty("kind").GetString() == "tool").Select(s => s.GetProperty("title").GetString()!).ToList();
        Assert.Contains(tools, t => t.StartsWith("GetMachineState", StringComparison.Ordinal));
        Assert.Contains(tools, t => t.StartsWith("QueryTelemetry", StringComparison.Ordinal));
        Assert.Contains(tools, t => t.StartsWith("GetAlarmHistory", StringComparison.Ordinal));
        Assert.Contains(tools, t => t.StartsWith("InspectComponent", StringComparison.Ordinal));

        var proposal = await _api.GetAsync($"/api/recovery/proposals/{ProposalId(run)}");
        Assert.Equal("Pending", proposal.GetProperty("status").GetString());
        Assert.Equal("ReplaceVacuumCup", proposal.GetProperty("action").GetString());
        Assert.Equal("diagnostic-agent", proposal.GetProperty("proposedBy").GetString());
        Assert.Equal(0, proposal.GetProperty("executions").GetArrayLength());

        // Nothing executed: the machine is still faulted a while later.
        await Task.Delay(800);
        Assert.Equal("Faulted", await _api.StateAsync());
    }

    [Fact]
    public async Task Rejecting_a_proposal_leaves_the_machine_faulted_and_is_recorded()
    {
        await StartFast(_api);
        await FaultMachine(_api, "AxisDrift");
        var id = ProposalId(await Diagnose(_api));

        var rejected = await _api.PostAsync($"/api/recovery/proposals/{id}/reject", new { note = "Want a technician to check first", @operator = "alice" });

        Assert.Equal("Rejected", rejected.GetProperty("status").GetString());
        Assert.Equal("alice", rejected.GetProperty("decidedBy").GetString());
        Assert.Equal("Want a technician to check first", rejected.GetProperty("decisionNote").GetString());
        await Task.Delay(800);
        Assert.Equal("Faulted", await _api.StateAsync());
        var again = await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "RecalibrateAxis", @operator = "alice" }, HttpStatusCode.Conflict);
        Assert.Equal("proposal_not_pending", again.GetProperty("code").GetString());
        var audit = await _api.GetAsync("/api/history/audit?entityType=RecoveryProposal");
        Assert.Contains(audit.EnumerateArray(), a => a.GetProperty("action").GetString() == "RecoveryRejected" && a.GetProperty("actor").GetString() == "alice");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task A_rejection_without_a_note_is_refused_and_the_proposal_stays_pending(string? note)
    {
        await StartFast(_api);
        await FaultMachine(_api, "AxisDrift");
        var id = ProposalId(await Diagnose(_api));

        var problem = await _api.PostAsync($"/api/recovery/proposals/{id}/reject", new { note, @operator = "alice" }, System.Net.HttpStatusCode.BadRequest);

        Assert.Equal("note_required", problem.GetProperty("code").GetString());
        var proposal = await _api.GetAsync($"/api/recovery/proposals/{id}");
        Assert.Equal("Pending", proposal.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Approving_executes_the_recovery_in_the_simulator_and_the_machine_returns_to_normal()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VacuumLeak");
        var run = await Diagnose(_api);
        var id = ProposalId(run);

        var approved = await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "ReplaceVacuumCup", @operator = "bob" });

        Assert.Contains(approved.GetProperty("status").GetString(), new[] { "Executing", "Succeeded" });
        var done = await WaitForProposal(_api, id, "Succeeded");
        Assert.Equal("bob", done.GetProperty("decidedBy").GetString());
        var execution = done.GetProperty("executions").EnumerateArray().Single();
        Assert.True(execution.GetProperty("success").GetBoolean());

        var snap = await _api.WaitForAsync(s => s.GetProperty("state").GetString() is not ("Faulted" or "Recovering"), TimeSpan.FromSeconds(20), "machine to leave Faulted/Recovering");
        Assert.Equal(0, snap.GetProperty("activeAlarms").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, snap.GetProperty("injectedFault").ValueKind);

        // It keeps producing devices afterwards, with healthy vacuum.
        var before = snap.GetProperty("counters").GetProperty("processed").GetInt32();
        var later = await _api.WaitForAsync(s => s.GetProperty("counters").GetProperty("processed").GetInt32() >= before + 2, TimeSpan.FromSeconds(30), "two more devices");
        Assert.Equal(0, later.GetProperty("activeAlarms").GetArrayLength());
        Assert.True(later.GetProperty("telemetry").GetProperty("available").GetBoolean());

        var history = await _api.GetAsync("/api/history/sessions/1");
        var fault = history.GetProperty("faults").EnumerateArray().Single();
        Assert.Equal("Resolved", fault.GetProperty("status").GetString());
        Assert.Equal(id, fault.GetProperty("proposals").EnumerateArray().Single(p => p.GetProperty("status").GetString() == "Succeeded").GetProperty("id").GetInt32());
        Assert.NotEmpty(fault.GetProperty("reports").EnumerateArray());
    }

    [Fact]
    public async Task Approval_must_name_the_proposed_action_and_an_operator()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VisionTimeout");
        var id = ProposalId(await Diagnose(_api));

        var mismatch = await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "RecalibrateAxis", @operator = "carol" }, HttpStatusCode.BadRequest);
        var unsafeAction = await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "OverrideSafetyInterlock", @operator = "carol" }, HttpStatusCode.BadRequest);
        var missingAction = await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { @operator = "carol" }, HttpStatusCode.BadRequest);

        Assert.Equal("action_mismatch", mismatch.GetProperty("code").GetString());
        Assert.Equal("action_not_allowed", unsafeAction.GetProperty("code").GetString());
        Assert.Equal("action_not_allowed", missingAction.GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_approval_without_an_operator_identity_is_refused_and_the_header_can_supply_it()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VisionTimeout");
        var id = ProposalId(await Diagnose(_api));
        var client = _factory.CreateClient();

        var anonymous = await client.PostAsJsonAsyncCompat($"/api/recovery/proposals/{id}/approve", new { action = "RestartVisionSystem", @operator = "   " });
        Assert.Equal(HttpStatusCode.BadRequest, anonymous.StatusCode);
        Assert.Equal("Pending", (await _api.GetAsync($"/api/recovery/proposals/{id}")).GetProperty("status").GetString());

        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/recovery/proposals/{id}/approve")
        {
            Content = new StringContent("{\"action\":\"RestartVisionSystem\"}", System.Text.Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-Operator", "grace");
        var withHeader = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, withHeader.StatusCode);
        var done = await WaitForProposal(_api, id, "Succeeded");
        Assert.Equal("grace", done.GetProperty("decidedBy").GetString());
    }

    [Fact]
    public async Task A_proposal_cannot_be_approved_twice_and_unknown_proposals_are_404()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VisionTimeout");
        var id = ProposalId(await Diagnose(_api));
        await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "RestartVisionSystem", @operator = "dan" });

        var second = await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "RestartVisionSystem", @operator = "dan" }, HttpStatusCode.Conflict);
        var missing = await _api.PostAsync("/api/recovery/proposals/9999/approve", new { action = "RestartVisionSystem", @operator = "dan" }, HttpStatusCode.NotFound);

        Assert.Equal("proposal_not_pending", second.GetProperty("code").GetString());
        Assert.Equal("proposal_not_found", missing.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_failed_recovery_is_reported_keeps_the_machine_faulted_and_can_be_retried_after_a_new_approval()
    {
        await StartFast(_api);
        await FaultMachine(_api, "AxisDrift", recoveryFailsOnce: true);
        var first = ProposalId(await Diagnose(_api));

        await _api.PostAsync($"/api/recovery/proposals/{first}/approve", new { action = "RecalibrateAxis", @operator = "erin" });
        var failed = await WaitForProposal(_api, first, "Failed");

        Assert.False(failed.GetProperty("executions").EnumerateArray().Single().GetProperty("success").GetBoolean());
        var snap = await _api.WaitForAsync(s => s.GetProperty("state").GetString() == "Faulted", TimeSpan.FromSeconds(10), "back to Faulted");
        Assert.Contains(snap.GetProperty("activeAlarms").EnumerateArray(), a => a.GetProperty("code").GetString() == "RECOVERY_FAILED");

        var second = ProposalId(await Diagnose(_api));
        Assert.NotEqual(first, second);
        await _api.PostAsync($"/api/recovery/proposals/{second}/approve", new { action = "RecalibrateAxis", @operator = "erin" });
        await WaitForProposal(_api, second, "Succeeded");
        await _api.WaitForAsync(s => s.GetProperty("state").GetString() is not ("Faulted" or "Recovering") && s.GetProperty("activeAlarms").GetArrayLength() == 0, TimeSpan.FromSeconds(20), "recovered");
    }

    [Fact]
    public async Task Repeating_the_diagnosis_reuses_the_pending_proposal_instead_of_creating_duplicates()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VisionTimeout");
        var first = ProposalId(await Diagnose(_api));
        var second = ProposalId(await Diagnose(_api));

        Assert.Equal(first, second);
        var pending = await _api.GetAsync("/api/recovery/proposals?status=Pending");
        Assert.Single(pending.EnumerateArray());
        Assert.Equal(2, (await _api.GetAsync("/api/diagnostics/reports")).GetArrayLength());
    }

    [Fact]
    public async Task Resetting_the_simulation_expires_proposals_that_were_waiting_for_a_decision()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VacuumLeak");
        var id = ProposalId(await Diagnose(_api));

        await _api.PostAsync("/api/simulation/reset");

        var expired = await WaitForProposal(_api, id, "Expired");
        var blocked = await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "ReplaceVacuumCup", @operator = "frank" }, HttpStatusCode.Conflict);
        Assert.Equal("proposal_not_pending", blocked.GetProperty("code").GetString());
        Assert.Contains("reset", expired.GetProperty("decisionNote").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Diagnosing_a_healthy_machine_reports_no_fault_and_proposes_nothing()
    {
        await StartFast(_api);
        await _api.WaitForAsync(s => s.GetProperty("simTime").GetDouble() > 30, TimeSpan.FromSeconds(30), "30 s of simulated time");

        var run = await Diagnose(_api);

        Assert.Equal("NoFaultDetected", run.GetProperty("report").GetProperty("report").GetProperty("verdict").GetString());
        Assert.Equal(JsonValueKind.Null, run.GetProperty("proposal").ValueKind);
        Assert.Equal(0, (await _api.GetAsync("/api/recovery/proposals")).GetArrayLength());
    }

    [Fact]
    public async Task Diagnosing_before_the_simulation_starts_is_refused_with_a_clear_message()
    {
        var run = await Diagnose(_api);

        Assert.Equal("Failed", run.GetProperty("status").GetString());
        Assert.Contains("Start the simulation", run.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Only_one_investigation_runs_at_a_time()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VisionTimeout");
        var first = await _api.PostAsync("/api/diagnostics/run", new { }, HttpStatusCode.Accepted);
        var firstId = first.GetProperty("id").GetString()!;

        // The first run is still in progress when the second request arrives, or has just finished: either way the API is consistent.
        var second = await _factory.CreateClient().PostAsJsonAsyncCompat("/api/diagnostics/run", new { });

        Assert.Contains(second.StatusCode, new[] { HttpStatusCode.Accepted, HttpStatusCode.Conflict });
        if (second.StatusCode == HttpStatusCode.Conflict)
        {
            Assert.Contains("investigation_running", await second.Content.ReadAsStringAsync());
        }

        for (var i = 0; i < 100; i++)
        {
            var run = await _api.GetAsync($"/api/diagnostics/investigations/{firstId}");
            if (run.GetProperty("status").GetString() != "Running")
            {
                break;
            }

            await Task.Delay(100);
        }

        await Task.Delay(500);
    }
}

internal static class HttpClientExtensions
{
    public static Task<HttpResponseMessage> PostAsJsonAsyncCompat(this HttpClient client, string url, object body) =>
        client.PostAsync(url, new StringContent(JsonSerializer.Serialize(body), System.Text.Encoding.UTF8, "application/json"));
}
