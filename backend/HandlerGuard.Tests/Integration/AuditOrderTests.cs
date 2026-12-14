using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Simulation;
using Microsoft.Extensions.DependencyInjection;
using static HandlerGuard.Tests.Integration.WorkflowTestKit;

namespace HandlerGuard.Tests.Integration;

/// <summary>
/// Regression for the Windows CI failure "ReportCreated should appear after MachineFaulted": the machine's events are recorded
/// by a background loop after the engine raised them, so a diagnosis started the moment a snapshot said "Faulted" could write
/// its report (and the audit row for it) BEFORE the loop had recorded the fault itself.
/// </summary>
public class AuditOrderTests
{
    /// <summary>
    /// Makes the race window long and certain instead of a matter of scheduler luck: the first time a snapshot with the
    /// machine Faulted is published, this observer (which runs before the events of that snapshot are recorded) stalls.
    /// </summary>
    private sealed class StallOnFirstFault : IMachineSnapshotObserver
    {
        /// <summary>Far longer than a whole diagnosis takes (well under a second), so an unfixed pipeline loses the race EVERY time.</summary>
        private const int StallMs = 3500;

        private int _stalled;

        public async Task ObserveAsync(MachineSnapshot snapshot, CancellationToken ct)
        {
            if (snapshot.State == MachineState.Faulted && Interlocked.Exchange(ref _stalled, 1) == 0)
            {
                await Task.Delay(StallMs, ct);
            }
        }
    }

    private static HandlerGuardFactory NewFactory(bool stall) => new()
    {
        ConfigureServices = stall ? services => services.AddSingleton<IMachineSnapshotObserver>(new StallOnFirstFault()) : null,
    };

    private static async Task<List<JsonElement>> Audit(ApiTestClient api) =>
        (await api.GetAsync("/api/history/audit?limit=500")).EnumerateArray().Reverse().ToList();

    private static void AssertAuditIsOrdered(List<JsonElement> audit)
    {
        var ids = audit.Select(e => e.GetProperty("id").GetInt32()).ToList();
        Assert.Equal(ids.OrderBy(x => x), ids);
        Assert.Equal(ids.Distinct().Count(), ids.Count);
        var times = audit.Select(e => e.GetProperty("timestamp").GetDateTimeOffset()).ToList();
        Assert.Equal(times.OrderBy(x => x), times);
    }

    private static int FirstIndex(List<JsonElement> audit, string action) =>
        audit.FindIndex(e => e.GetProperty("action").GetString() == action);

    /// <summary>The fault is in the audit trail AND comes before every report. (A missing fault row is index -1: never pass on that.)</summary>
    private static void AssertFaultRecordedBeforeReports(List<JsonElement> audit, string because = "")
    {
        var faulted = FirstIndex(audit, "MachineFaulted");
        Assert.True(faulted >= 0, $"MachineFaulted is missing from the audit trail when the report exists {because}");
        var reports = audit.Select((e, i) => (e, i)).Where(x => x.e.GetProperty("action").GetString() == "ReportCreated").Select(x => x.i).ToList();
        Assert.NotEmpty(reports);
        Assert.All(reports, i => Assert.True(i > faulted, $"ReportCreated at {i} is not after MachineFaulted at {faulted} {because}"));
    }

    private static async Task<JsonElement> SingleFault(ApiTestClient api) =>
        (await api.GetAsync("/api/history/sessions/1")).GetProperty("faults").EnumerateArray().Single();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_fault_event_is_persisted_before_the_report_and_the_report_is_linked_to_that_fault(bool slowEventHandling)
    {
        using var factory = NewFactory(slowEventHandling);
        var api = new ApiTestClient(factory.CreateClient());
        await StartFast(api);
        await FaultMachine(api, "VisionTimeout");

        // Diagnose at the first possible instant: the snapshot already says Faulted, the recorder may not have caught up.
        var run = await Diagnose(api);
        Assert.Equal("Completed", run.GetProperty("status").GetString());

        var audit = await Audit(api);
        AssertAuditIsOrdered(audit);
        var faulted = FirstIndex(audit, "MachineFaulted");
        var report = FirstIndex(audit, "ReportCreated");
        Assert.True(faulted >= 0, "MachineFaulted must be in the audit trail");
        Assert.True(report > faulted, $"ReportCreated (#{report}) must come after MachineFaulted (#{faulted})");

        var fault = await SingleFault(api);
        var reports = fault.GetProperty("reports");
        Assert.Equal(1, reports.GetArrayLength());
        Assert.Equal(0, (await api.GetAsync("/api/history/sessions/1")).GetProperty("unlinkedReports").GetArrayLength());
        Assert.True(reports[0].GetProperty("createdAt").GetDateTimeOffset() >= fault.GetProperty("faultedAt").GetDateTimeOffset());
    }

    [Theory]
    [InlineData("VacuumLeak")]
    [InlineData("AxisDrift")]
    [InlineData("VisionTimeout")]
    public async Task Every_fault_type_is_recorded_before_its_report_even_when_event_handling_stalls(string fault)
    {
        using var factory = NewFactory(true);
        var api = new ApiTestClient(factory.CreateClient());
        await StartFast(api);
        await FaultMachine(api, fault);
        await Diagnose(api);

        var audit = await Audit(api);
        AssertAuditIsOrdered(audit);
        AssertFaultRecordedBeforeReports(audit, fault);
        Assert.Equal(1, (await SingleFault(api)).GetProperty("reports").GetArrayLength());
    }

    [Fact]
    public async Task Concurrent_diagnoses_and_decisions_never_produce_inconsistent_audit_ordering()
    {
        using var factory = NewFactory(true);
        var api = new ApiTestClient(factory.CreateClient());
        await StartFast(api);
        await FaultMachine(api, "VacuumLeak");

        // Six diagnoses started at the same instant, right after the fault. Some are refused (one investigation at a time).
        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => factory.CreateClient().PostAsJsonAsync("/api/diagnostics/run", new { })));
        Assert.Contains(responses, r => r.StatusCode == HttpStatusCode.Accepted);
        Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.Conflict, r.StatusCode.ToString()));
        var started = responses.Where(r => r.StatusCode == HttpStatusCode.Accepted).ToList();
        foreach (var r in started)
        {
            var id = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement.GetProperty("id").GetString()!;
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < deadline && (await api.GetAsync($"/api/diagnostics/investigations/{id}")).GetProperty("status").GetString() == "Running")
            {
                await Task.Delay(100);
            }
        }

        // ... and then a decision racing with another diagnosis.
        var diag = await Diagnose(api);
        var proposalId = ProposalId(diag);
        var decisions = await Task.WhenAll(
            factory.CreateClient().PostAsJsonAsync($"/api/recovery/proposals/{proposalId}/approve", new { action = "ReplaceVacuumCup", @operator = "alice" }),
            factory.CreateClient().PostAsJsonAsync($"/api/recovery/proposals/{proposalId}/reject", new { note = "no", @operator = "bob" }),
            factory.CreateClient().PostAsJsonAsync("/api/diagnostics/run", new { }));
        Assert.Equal(1, decisions.Take(2).Count(r => r.IsSuccessStatusCode));

        var audit = await Audit(api);
        AssertAuditIsOrdered(audit);
        var faultedAt = FirstIndex(audit, "MachineFaulted");
        Assert.True(faultedAt >= 0);
        Assert.Equal(1, audit.Count(e => e.GetProperty("action").GetString() == "MachineFaulted"));
        for (var i = 0; i < audit.Count; i++)
        {
            if (audit[i].GetProperty("action").GetString() == "ReportCreated")
            {
                Assert.True(i > faultedAt, $"ReportCreated at {i} before MachineFaulted at {faultedAt}");
            }
        }

        // every report belongs to the one fault
        Assert.Equal(0, (await api.GetAsync("/api/history/sessions/1")).GetProperty("unlinkedReports").GetArrayLength());
    }

    public static IEnumerable<object[]> TenRuns() => Enumerable.Range(0, 10).Select(i => new object[] { i });

    [Theory]
    [MemberData(nameof(TenRuns))]
    public async Task The_ordering_holds_on_every_one_of_many_repeated_runs(int run)
    {
        using var factory = NewFactory(run % 2 == 0);
        var api = new ApiTestClient(factory.CreateClient());
        await StartFast(api);
        await FaultMachine(api, "AxisDrift");
        await Diagnose(api);

        var audit = await Audit(api);
        AssertAuditIsOrdered(audit);
        AssertFaultRecordedBeforeReports(audit, $"(run {run})");
        Assert.Equal(1, (await SingleFault(api)).GetProperty("reports").GetArrayLength());
    }
}
