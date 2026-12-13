using System.Text.Json;
using static HandlerGuard.Tests.Integration.WorkflowTestKit;

namespace HandlerGuard.Tests.Integration;

/// <summary>The stored history must say what actually happened, including for the awkward paths.</summary>
public class HistoryFidelityTests : IDisposable
{
    private readonly HandlerGuardFactory _factory = new();
    private readonly ApiTestClient _api;

    public HistoryFidelityTests()
    {
        _api = new ApiTestClient(_factory.CreateClient());
    }

    public void Dispose() => _factory.Dispose();

    private async Task<JsonElement> Session(int id) => await _api.GetAsync($"/api/history/sessions/{id}");

    [Fact]
    public async Task A_fault_withdrawn_before_it_tripped_is_recorded_as_withdrawn_and_never_as_a_machine_fault()
    {
        await StartFast(_api, 2);
        await _api.PostAsync("/api/faults/inject", new { type = "VacuumLeak" });
        await _api.WaitForAsync(s => s.GetProperty("injectedFault").ValueKind != JsonValueKind.Null, TimeSpan.FromSeconds(5), "injected");
        await _api.PostAsync("/api/faults/clear");

        // History is written from the simulator's event stream (published every 100 ms), so wait for it to catch up.
        var detail = await Session(1);
        for (var i = 0; i < 50 && !(detail.GetProperty("faults").GetArrayLength() == 1 && detail.GetProperty("faults")[0].GetProperty("status").GetString() == "Withdrawn"); i++)
        {
            await Task.Delay(100);
            detail = await Session(1);
        }

        var fault = detail.GetProperty("faults").EnumerateArray().Single();
        Assert.Equal("Withdrawn", fault.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, fault.GetProperty("faultedAt").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, fault.GetProperty("resolvedAt").ValueKind);
        Assert.Equal("Idle", await _api.StateAsync() is "Faulted" ? "Faulted" : "Idle");
    }

    [Fact]
    public async Task Resetting_during_a_fault_closes_the_session_and_fault_and_expires_the_proposal_with_an_honest_reason()
    {
        await StartFast(_api);
        await FaultMachine(_api, "AxisDrift");
        var id = ProposalId(await Diagnose(_api));

        await _api.PostAsync("/api/simulation/reset");
        await _api.WaitForAsync(s => s.GetProperty("mode").GetString() == "Stopped", TimeSpan.FromSeconds(5), "reset");
        await WaitForProposal(_api, id, "Expired");

        var detail = await Session(1);
        Assert.Equal("reset", detail.GetProperty("session").GetProperty("endReason").GetString());
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("session").GetProperty("endedAt").ValueKind);
        var fault = detail.GetProperty("faults").EnumerateArray().Single();
        Assert.NotEqual("Resolved", fault.GetProperty("status").GetString()); // the fault was NOT fixed, the session was discarded
        Assert.NotEqual(JsonValueKind.Null, fault.GetProperty("resolvedAt").ValueKind);
        var proposal = fault.GetProperty("proposals").EnumerateArray().Single();
        Assert.Equal("Expired", proposal.GetProperty("status").GetString());
        Assert.Equal(0, proposal.GetProperty("executions").GetArrayLength());
    }

    [Fact]
    public async Task A_failed_then_successful_recovery_shows_both_attempts_in_order_on_the_same_fault()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VacuumLeak", recoveryFailsOnce: true);
        var first = ProposalId(await Diagnose(_api));
        await _api.PostAsync($"/api/recovery/proposals/{first}/approve", new { action = "ReplaceVacuumCup", @operator = "ann" });
        await WaitForProposal(_api, first, "Failed");
        var second = ProposalId(await Diagnose(_api));
        await _api.PostAsync($"/api/recovery/proposals/{second}/approve", new { action = "ReplaceVacuumCup", @operator = "ann" });
        await WaitForProposal(_api, second, "Succeeded");

        var fault = (await Session(1)).GetProperty("faults").EnumerateArray().Single();

        Assert.Equal("Resolved", fault.GetProperty("status").GetString());
        var statuses = fault.GetProperty("proposals").EnumerateArray().Select(p => p.GetProperty("status").GetString()).ToList();
        Assert.Equal(["Failed", "Succeeded"], statuses);
        Assert.Equal(2, fault.GetProperty("reports").GetArrayLength());
        var audit = (await _api.GetAsync("/api/history/audit?limit=300")).EnumerateArray().Reverse().Select(a => a.GetProperty("action").GetString()).ToList();
        Assert.True(audit.IndexOf("RecoveryFailed") < audit.IndexOf("RecoverySucceeded"));
        Assert.Equal(1, audit.Count(a => a == "FaultResolved"));
    }

    [Fact]
    public async Task Diagnosing_a_healthy_machine_stores_an_unlinked_report_and_no_fault_or_proposal()
    {
        await StartFast(_api);
        await _api.WaitForAsync(s => s.GetProperty("simTime").GetDouble() > 30, TimeSpan.FromSeconds(30), "30 s");

        await Diagnose(_api);

        var detail = await Session(1);
        Assert.Equal(0, detail.GetProperty("faults").GetArrayLength());
        Assert.Equal(1, detail.GetProperty("unlinkedReports").GetArrayLength());
        Assert.Equal("NoFaultDetected", detail.GetProperty("unlinkedReports")[0].GetProperty("verdict").GetString());
        Assert.Equal(0, (await _api.GetAsync("/api/recovery/proposals")).GetArrayLength());
    }

    [Fact]
    public async Task Stored_report_numbers_are_the_ones_the_machine_actually_showed_when_it_faulted()
    {
        await StartFast(_api);
        var faulted = await FaultMachine(_api, "VacuumLeak");
        var run = await Diagnose(_api);

        var report = run.GetProperty("report").GetProperty("report");
        // Trend evidence carries the slope (kPa/s) in Value, so only the baseline comparison is a vacuum level.
        var recorded = report.GetProperty("evidence").EnumerateArray().Where(e => e.GetProperty("metric").GetString() == "vacuum_hold_kpa" && e.GetProperty("source").GetString() == "CompareWithBaseline" && e.GetProperty("value").ValueKind == JsonValueKind.Number).Select(e => e.GetProperty("value").GetDouble()).ToList();

        Assert.NotEmpty(recorded);
        var alarms = faulted.GetProperty("activeAlarms").EnumerateArray().Select(a => a.GetProperty("code").GetString()).ToList();
        var reportAlarms = report.GetProperty("relevantAlarms").EnumerateArray().Select(a => a.GetProperty("code").GetString()).ToList();
        Assert.All(reportAlarms.Where(c => c is not null), c => Assert.Contains(c, alarms));
        Assert.All(recorded, v => Assert.InRange(v, 0, 75)); // physically plausible hold vacuum (baseline 70 kPa)
        Assert.True(recorded.Min() < 45, $"a faulted vacuum leak should show vacuum below the warning level, saw {recorded.Min()}");
    }

    [Fact]
    public async Task A_proposal_never_shows_a_final_status_before_its_audit_entry_exists()
    {
        // Regression: the status change and its audit row used to be two separate commits, so a client polling the proposal
        // could see "Succeeded" while "RecoverySucceeded" was not yet in the audit trail (seen on the Windows CI runner).
        await StartFast(_api);
        await FaultMachine(_api, "VisionTimeout");
        var id = ProposalId(await Diagnose(_api));
        await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "RestartVisionSystem", @operator = "eve" });

        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < deadline)
        {
            var status = (await _api.GetAsync($"/api/recovery/proposals/{id}")).GetProperty("status").GetString();
            if (status is "Succeeded" or "Failed")
            {
                var audit = (await _api.GetAsync("/api/history/audit?limit=300")).EnumerateArray().Select(e => e.GetProperty("action").GetString()).ToList();
                Assert.Contains("RecoveryApproved", audit);
                Assert.Contains(status == "Succeeded" ? "RecoverySucceeded" : "RecoveryFailed", audit);
                return;
            }

            await Task.Delay(2);
        }

        Assert.Fail("the recovery did not finish in time");
    }

    [Fact]
    public async Task Audit_entries_are_written_in_causal_order_with_increasing_ids_and_timestamps()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VisionTimeout");
        var id = ProposalId(await Diagnose(_api));
        await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "RestartVisionSystem", @operator = "eve" });
        await WaitForProposal(_api, id, "Succeeded");

        var entries = (await _api.GetAsync("/api/history/audit?limit=300")).EnumerateArray().Reverse().ToList();

        var ids = entries.Select(e => e.GetProperty("id").GetInt32()).ToList();
        Assert.Equal(ids.OrderBy(x => x), ids);
        Assert.True(actions0(entries).IndexOf("RecoverySucceeded") > actions0(entries).IndexOf("RecoveryApproved"));
        Assert.True(actions0(entries).IndexOf("FaultResolved") > actions0(entries).IndexOf("RecoveryApproved"));
        var times = entries.Select(e => e.GetProperty("timestamp").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderBy(x => x), times);
        var actions = entries.Select(e => e.GetProperty("action").GetString()).ToList();
        // FaultResolved and RecoverySucceeded are two records of the same simulator event, so their relative order is not significant.
        string[] causal = ["SessionStarted", "FaultInjected", "MachineFaulted", "ReportCreated", "RecoveryProposed", "RecoveryApproved"];
        var last = -1;
        foreach (var a in causal)
        {
            var at = actions.IndexOf(a);
            Assert.True(at > last, $"{a} should appear after the previous step (index {at} vs {last}); actions: {string.Join(",", actions)}");
            last = at;
        }
    }

    private static List<string?> actions0(List<JsonElement> entries) => entries.Select(e => e.GetProperty("action").GetString()).ToList();
}
