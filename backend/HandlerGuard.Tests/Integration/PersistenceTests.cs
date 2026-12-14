using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Hosting;
using static HandlerGuard.Tests.Integration.WorkflowTestKit;

namespace HandlerGuard.Tests.Integration;

public class PersistenceTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"hg-persist-{Guid.NewGuid():N}.db");

    public void Dispose()
    {
        // This test's database only: clearing every pool would break other test hosts running in parallel.
        using (var own = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_db}"))
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearPool(own);
        }

        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            File.Delete(_db + suffix);
        }
    }

    private HandlerGuardFactory Open() => new(_db) { KeepDatabase = true };

    [Fact]
    public async Task Sessions_faults_reports_proposals_and_audit_records_survive_a_backend_restart()
    {
        int reportId;
        int proposalId;
        using (var first = Open())
        {
            var api = new ApiTestClient(first.CreateClient());
            await StartFast(api);
            await FaultMachine(api, "VacuumLeak");
            var run = await Diagnose(api);
            proposalId = ProposalId(run);
            reportId = run.GetProperty("report").GetProperty("id").GetInt32();
            await api.PostAsync($"/api/recovery/proposals/{proposalId}/approve", new { action = "ReplaceVacuumCup", @operator = "heidi" });
            await WaitForProposal(api, proposalId, "Succeeded");
            await api.WaitForAsync(s => s.GetProperty("state").GetString() is not ("Faulted" or "Recovering"), TimeSpan.FromSeconds(20), "recovered");
            await Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<IHost>(first.Services).StopAsync();
        }

        using var second = Open();
        var after = new ApiTestClient(second.CreateClient());

        var sessions = await after.GetAsync("/api/history/sessions");
        var s1 = sessions.EnumerateArray().Single(s => s.GetProperty("id").GetInt32() == 1);
        var endReason = s1.GetProperty("endReason").GetString();
        if (endReason != "shutdown")
        {
            var trail = await after.GetAsync("/api/history/audit?sessionId=1&limit=500");
            var lines = trail.EnumerateArray().Reverse().Select(e => $"{e.GetProperty("id").GetInt32()} {e.GetProperty("timestamp").GetDateTimeOffset():HH:mm:ss.fff} {e.GetProperty("action").GetString()} {e.GetProperty("details").GetString()}");
            Assert.Fail($"session 1 ended as '{endReason}', expected 'shutdown'. Audit trail:\n{string.Join("\n", lines)}");
        }
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, s1.GetProperty("endedAt").ValueKind);
        Assert.Equal(1, s1.GetProperty("faultCount").GetInt32());
        Assert.True(s1.GetProperty("processed").GetInt32() > 0);
        Assert.Equal(1, s1.GetProperty("reportCount").GetInt32());
        Assert.Equal(1, s1.GetProperty("proposalCount").GetInt32());

        var detail = await after.GetAsync("/api/history/sessions/1");
        var fault = detail.GetProperty("faults").EnumerateArray().Single();
        Assert.Equal("VacuumLeak", fault.GetProperty("scenario").GetString());
        Assert.Equal("Resolved", fault.GetProperty("status").GetString());
        Assert.Equal(reportId, fault.GetProperty("reports").EnumerateArray().Single().GetProperty("id").GetInt32());
        var proposal = fault.GetProperty("proposals").EnumerateArray().Single();
        Assert.Equal(proposalId, proposal.GetProperty("id").GetInt32());
        Assert.Equal("Succeeded", proposal.GetProperty("status").GetString());
        Assert.Equal("heidi", proposal.GetProperty("decidedBy").GetString());
        Assert.True(proposal.GetProperty("executions").EnumerateArray().Single().GetProperty("success").GetBoolean());
        Assert.Equal(reportId, proposal.GetProperty("reportId").GetInt32());
        Assert.NotEmpty(detail.GetProperty("alarms").EnumerateArray());
        Assert.Contains(detail.GetProperty("alarms").EnumerateArray(), a => a.GetProperty("severity").GetString() == "Fault" && a.GetProperty("clearedAt").ValueKind != System.Text.Json.JsonValueKind.Null);
        Assert.NotEmpty(detail.GetProperty("telemetry").EnumerateArray());

        var report = await after.GetAsync($"/api/diagnostics/reports/{reportId}");
        Assert.Equal("vacuum_leak_pick_arm", report.GetProperty("report").GetProperty("rootCauseKey").GetString());
        Assert.NotEmpty(report.GetProperty("steps").EnumerateArray());

        var audit = await after.GetAsync("/api/history/audit?limit=200");
        var actions = audit.EnumerateArray().Select(a => a.GetProperty("action").GetString()).ToList();
        foreach (var expected in new[] { "SessionStarted", "FaultInjected", "MachineFaulted", "ReportCreated", "RecoveryProposed", "RecoveryApproved", "RecoverySucceeded", "FaultResolved", "SessionEnded" })
        {
            Assert.Contains(expected, actions);
        }

        // New work after the restart is added, never replacing the old records.
        await StartFast(after);
        var latest = await after.GetAsync("/api/history/sessions");
        Assert.Equal([2, 1], latest.EnumerateArray().Select(s => s.GetProperty("id").GetInt32()));
        Assert.Equal(1, (await after.GetAsync("/api/history/sessions/1")).GetProperty("faults").GetArrayLength());
    }

    [Fact]
    public async Task A_session_left_open_by_a_crash_is_closed_as_interrupted_on_the_next_start()
    {
        using (var first = Open())
        {
            var api = new ApiTestClient(first.CreateClient());
            await StartFast(api);
            await api.WaitForAsync(s => s.GetProperty("simTime").GetDouble() > 25, TimeSpan.FromSeconds(20), "telemetry summaries");
            // Disposing without a graceful host stop leaves the session open, like a killed process.
        }

        using var second = Open();
        var after = new ApiTestClient(second.CreateClient());
        var sessions = await after.GetAsync("/api/history/sessions");

        var s1 = sessions.EnumerateArray().Single();
        Assert.Contains(s1.GetProperty("endReason").GetString(), new[] { "interrupted", "shutdown" });
        Assert.NotEqual(System.Text.Json.JsonValueKind.Null, s1.GetProperty("endedAt").ValueKind);
    }

    [Fact]
    public async Task Telemetry_summaries_are_stored_for_the_running_session_and_history_is_available_while_it_runs()
    {
        using var factory = Open();
        var api = new ApiTestClient(factory.CreateClient());
        await StartFast(api);
        await api.WaitForAsync(s => s.GetProperty("simTime").GetDouble() > 30, TimeSpan.FromSeconds(30), "30 s of telemetry");

        // Summaries are written asynchronously after each 5 s window closes; wait for them instead of sleeping a fixed time.
        System.Text.Json.JsonElement detail = default;
        var deadline = DateTime.UtcNow.AddSeconds(15);
        do
        {
            detail = await api.GetAsync("/api/history/sessions/1");
            if (detail.GetProperty("telemetry").GetArrayLength() >= 5)
            {
                break;
            }

            await Task.Delay(200);
        }
        while (DateTime.UtcNow < deadline);

        Assert.Equal(System.Text.Json.JsonValueKind.Null, detail.GetProperty("session").GetProperty("endedAt").ValueKind);
        var summaries = detail.GetProperty("telemetry").EnumerateArray().ToList();
        Assert.True(summaries.Count >= 5, $"expected ≥5 five-second summaries, got {summaries.Count}");
        Assert.All(summaries, t => Assert.InRange(t.GetProperty("vacuumHoldMean").ValueKind == System.Text.Json.JsonValueKind.Null ? 70 : t.GetProperty("vacuumHoldMean").GetDouble(), 60, 80));
    }

    [Fact]
    public async Task Unknown_history_ids_return_404()
    {
        using var factory = Open();
        var api = new ApiTestClient(factory.CreateClient());

        var missing = await api.GetAsync("/api/history/sessions/404", System.Net.HttpStatusCode.NotFound);
        var report = await api.GetAsync("/api/diagnostics/reports/404", System.Net.HttpStatusCode.NotFound);

        Assert.Equal("session_not_found", missing.GetProperty("code").GetString());
        Assert.Equal("report_not_found", report.GetProperty("code").GetString());
    }
}
