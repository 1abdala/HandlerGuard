using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using static HandlerGuard.Tests.Integration.WorkflowTestKit;

namespace HandlerGuard.Tests.Integration;

/// <summary>Regression tests for defects found during the independent review (see docs/REVIEW.md).</summary>
public class ApprovalConcurrencyTests : IDisposable
{
    private readonly HandlerGuardFactory _factory = new();
    private readonly ApiTestClient _api;

    public ApprovalConcurrencyTests()
    {
        _api = new ApiTestClient(_factory.CreateClient());
    }

    public void Dispose() => _factory.Dispose();

    private async Task<HttpResponseMessage> Post(string url, object body)
    {
        var client = _factory.CreateClient();
        return await client.PostAsync(url, new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"));
    }

    [Fact]
    public async Task Concurrent_approvals_and_a_rejection_of_one_proposal_produce_exactly_one_decision_and_one_execution()
    {
        await StartFast(_api);
        await FaultMachine(_api, "VacuumLeak");
        var id = ProposalId(await Diagnose(_api));

        var tasks = Enumerable.Range(0, 8).Select(_ => Post($"/api/recovery/proposals/{id}/approve", new { action = "ReplaceVacuumCup", @operator = "racer" }))
            .Concat(Enumerable.Range(0, 2).Select(_ => Post($"/api/recovery/proposals/{id}/reject", new { note = "no", @operator = "racer" })))
            .ToList();
        var responses = await Task.WhenAll(tasks);

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));

        var proposal = await _api.GetAsync($"/api/recovery/proposals/{id}");
        var rejected = proposal.GetProperty("status").GetString() == "Rejected";
        if (!rejected)
        {
            await WaitForProposal(_api, id, "Succeeded");
            proposal = await _api.GetAsync($"/api/recovery/proposals/{id}");
            Assert.Single(proposal.GetProperty("executions").EnumerateArray());
            Assert.True(proposal.GetProperty("executions")[0].GetProperty("success").GetBoolean());
        }
        else
        {
            Assert.Equal(0, proposal.GetProperty("executions").GetArrayLength());
            await Task.Delay(500);
            Assert.Equal("Faulted", await _api.StateAsync());
        }

        // The audit trail must tell one consistent story: a single decision for this proposal.
        var audit = await _api.GetAsync($"/api/history/audit?entityType=RecoveryProposal&entityId={id}&limit=100");
        var decisions = audit.EnumerateArray().Select(a => a.GetProperty("action").GetString()).Where(a => a is "RecoveryApproved" or "RecoveryRejected").ToList();
        Assert.Single(decisions);
        Assert.DoesNotContain(audit.EnumerateArray(), a => a.GetProperty("action").GetString() == "RecoveryStartFailed");
    }

    [Fact]
    public async Task A_proposal_that_succeeded_is_never_overwritten_with_Failed_by_a_late_duplicate_approval()
    {
        await StartFast(_api);
        await FaultMachine(_api, "AxisDrift");
        var id = ProposalId(await Diagnose(_api));
        await _api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "RecalibrateAxis", @operator = "a" });
        await WaitForProposal(_api, id, "Succeeded");

        var late = await Post($"/api/recovery/proposals/{id}/approve", new { action = "RecalibrateAxis", @operator = "a" });

        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.Equal("Succeeded", (await _api.GetAsync($"/api/recovery/proposals/{id}")).GetProperty("status").GetString());
    }
}

public class CrashRecoveryTests : IDisposable
{
    private readonly string _db = Path.Combine(Path.GetTempPath(), $"hg-crash-{Guid.NewGuid():N}.db");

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

    [Fact]
    public async Task After_an_unclean_shutdown_old_pending_proposals_are_expired_not_left_awaiting_approval()
    {
        int id;
        using (var first = new HandlerGuardFactory(_db) { KeepDatabase = true })
        {
            var api = new ApiTestClient(first.CreateClient());
            await StartFast(api);
            await FaultMachine(api, "VisionTimeout");
            id = ProposalId(await Diagnose(api));
            Assert.Equal("Pending", (await api.GetAsync($"/api/recovery/proposals/{id}")).GetProperty("status").GetString());
            // No graceful host stop: simulates a killed process.
        }

        using var second = new HandlerGuardFactory(_db) { KeepDatabase = true };
        var after = new ApiTestClient(second.CreateClient());

        var pending = await after.GetAsync("/api/recovery/proposals?status=Pending");
        Assert.Equal(0, pending.GetArrayLength());
        var proposal = await after.GetAsync($"/api/recovery/proposals/{id}");
        Assert.Equal("Expired", proposal.GetProperty("status").GetString());
        Assert.Contains("ended", proposal.GetProperty("decisionNote").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_recovery_that_was_executing_when_the_process_died_is_recorded_as_interrupted_not_executing_forever()
    {
        int id;
        using (var first = new HandlerGuardFactory(_db) { KeepDatabase = true })
        {
            var api = new ApiTestClient(first.CreateClient());
            await StartFast(api, 1);
            await FaultMachine(api, "VacuumLeak");
            id = ProposalId(await Diagnose(api));
            await api.PostAsync($"/api/recovery/proposals/{id}/approve", new { action = "ReplaceVacuumCup", @operator = "x" });
            Assert.Equal("Executing", (await api.GetAsync($"/api/recovery/proposals/{id}")).GetProperty("status").GetString());
        }

        using var second = new HandlerGuardFactory(_db) { KeepDatabase = true };
        var after = new ApiTestClient(second.CreateClient());

        var proposal = await after.GetAsync($"/api/recovery/proposals/{id}");
        Assert.Equal("Failed", proposal.GetProperty("status").GetString());
        var execution = proposal.GetProperty("executions").EnumerateArray().Single();
        Assert.False(execution.GetProperty("success").GetBoolean());
        Assert.Contains("interrupt", execution.GetProperty("result").GetString(), StringComparison.OrdinalIgnoreCase);
    }
}

public class WebSecurityTests : IDisposable
{
    private readonly HandlerGuardFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Theory]
    [InlineData("/api/simulation/reset")]
    [InlineData("/api/simulation/start")]
    [InlineData("/api/simulation/pause")]
    [InlineData("/api/faults/clear")]
    public async Task State_changing_requests_from_a_foreign_origin_are_refused(string path)
    {
        var client = _factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Add("Origin", "http://evil.example");

        var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("Stopped", (await new ApiTestClient(client).Snapshot()).GetProperty("mode").GetString());
    }

    [Fact]
    public async Task Requests_from_the_same_origin_or_a_configured_dev_origin_or_without_origin_are_allowed()
    {
        var client = _factory.CreateClient();
        foreach (var origin in new[] { "http://localhost", "http://localhost:5173", null })
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/simulation/reset");
            if (origin is not null)
            {
                request.Headers.Add("Origin", origin);
            }

            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);
        }
    }

    [Fact]
    public async Task Approval_endpoints_also_refuse_foreign_origins()
    {
        var client = _factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/recovery/proposals/1/approve")
        {
            Content = new StringContent("{\"action\":\"ReplaceVacuumCup\",\"operator\":\"mallory\"}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Origin", "http://evil.example");

        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public async Task Unexpected_host_headers_are_rejected_to_block_DNS_rebinding()
    {
        var client = _factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Host = "evil.example";

        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(request)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/health")).StatusCode);
    }

    [Fact]
    public async Task Responses_carry_hardening_headers_and_API_responses_are_not_cached()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/api/health");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Contains("frame-ancestors 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Malformed_requests_get_a_structured_problem_response()
    {
        var client = _factory.CreateClient();

        var badJson = await client.PostAsync("/api/faults/inject", new StringContent("{\"type\":", Encoding.UTF8, "application/json"));
        var wrongType = await client.PostAsync("/api/faults/inject", new StringContent("{\"type\":\"VacuumLeak\"}", Encoding.UTF8, "text/plain"));

        Assert.Equal(HttpStatusCode.BadRequest, badJson.StatusCode);
        Assert.Contains("\"status\":400", await badJson.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, wrongType.StatusCode);
    }

    [Fact]
    public async Task The_LLM_api_key_is_never_returned_by_any_endpoint()
    {
        const string secret = "sk-test-SECRET-9f8e7d6c";
        await using var llm = await MockLlmServer.StartAsync(MockLlmMode.Grounded);
        using var factory = new HandlerGuardFactory();
        factory.ExtraSettings["Llm:Endpoint"] = llm.Endpoint;
        factory.ExtraSettings["Llm:Model"] = "mock-model";
        factory.ExtraSettings["Llm:ApiKey"] = secret;
        var client = factory.CreateClient();
        var api = new ApiTestClient(client);
        await StartFast(api);
        await FaultMachine(api, "VacuumLeak");
        await Diagnose(api, TimeSpan.FromSeconds(60));

        var urls = new[]
        {
            "/api/health", "/api/diagnostics/status", "/api/diagnostics/reports", "/api/diagnostics/investigations/latest", "/api/machine/config",
            "/api/machine/snapshot", "/api/recovery/proposals", "/api/history/sessions", "/api/history/sessions/1", "/api/history/audit?limit=500", "/api/events", "/api/alarms",
        };
        foreach (var url in urls)
        {
            var body = await (await client.GetAsync(url)).Content.ReadAsStringAsync();
            Assert.DoesNotContain(secret, body);
        }

        // The model request carries the key as a bearer token (that is its purpose) but it must never be in the prompt text.
        Assert.DoesNotContain(secret, string.Join("\n", llm.Requests.Select(r => r.ToJsonString())));
    }
}

public class InvestigationRobustnessTests
{
    private sealed class ChangedUnderneathProposer : HandlerGuard.Core.Diagnostics.IRecoveryProposer
    {
        public Task<HandlerGuard.Core.Diagnostics.RecoveryProposalResult> ProposeAsync(HandlerGuard.Core.Diagnostics.ProposeRecoveryRequest request, CancellationToken ct = default) =>
            throw new HandlerGuard.Core.Common.ConflictException("Recovery is only allowed while the machine is Faulted (current state: Recovering).", "machine_not_faulted");
    }

    [Fact]
    public async Task If_the_machine_state_changes_before_the_proposal_is_created_the_investigation_still_completes_with_its_report()
    {
        using var factory = new HandlerGuardFactory
        {
            ConfigureServices = services =>
            {
                var existing = services.Where(d => d.ServiceType == typeof(HandlerGuard.Core.Diagnostics.IRecoveryProposer)).ToList();
                foreach (var d in existing)
                {
                    services.Remove(d);
                }

                services.AddSingleton<HandlerGuard.Core.Diagnostics.IRecoveryProposer>(new ChangedUnderneathProposer());
            },
        };
        var api = new ApiTestClient(factory.CreateClient());
        await StartFast(api);
        await FaultMachine(api, "AxisDrift");

        var run = await Diagnose(api);

        Assert.Equal("Completed", run.GetProperty("status").GetString());
        Assert.Equal("axis_positioning_drift", run.GetProperty("report").GetProperty("report").GetProperty("rootCauseKey").GetString());
        Assert.Equal(JsonValueKind.Null, run.GetProperty("proposal").ValueKind);
        var step = run.GetProperty("steps").EnumerateArray().Last(s => s.GetProperty("kind").GetString() == "proposal");
        Assert.Equal("error", step.GetProperty("status").GetString());
        Assert.Contains("no longer", step.GetProperty("detail").GetString(), StringComparison.OrdinalIgnoreCase);
    }
}

public class InputLimitTests : IDisposable
{
    private readonly HandlerGuardFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    private static StringContent Json(object body) => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    [Fact]
    public async Task Oversized_or_control_character_operator_names_are_rejected_before_anything_is_stored()
    {
        var client = _factory.CreateClient();
        var api = new ApiTestClient(client);
        await StartFast(api);
        await FaultMachine(api, "VisionTimeout");
        var id = ProposalId(await Diagnose(api));

        foreach (var bad in new[] { new string('a', 10_000), "line1\nFAKE LOG LINE", "tab\there", "\u001b[31mred" })
        {
            var approve = await client.PostAsync($"/api/recovery/proposals/{id}/approve", Json(new { action = "RestartVisionSystem", @operator = bad }));
            var reject = await client.PostAsync($"/api/recovery/proposals/{id}/reject", Json(new { note = "x", @operator = bad }));
            Assert.Equal(HttpStatusCode.BadRequest, approve.StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, reject.StatusCode);
            Assert.Contains("operator_invalid", await approve.Content.ReadAsStringAsync());
        }

        Assert.Equal("Pending", (await api.GetAsync($"/api/recovery/proposals/{id}")).GetProperty("status").GetString());
        var audit = await api.GetAsync("/api/history/audit?limit=500");
        Assert.DoesNotContain(audit.EnumerateArray(), a => (a.GetProperty("actor").GetString() ?? string.Empty).Length > 64);
    }

    [Fact]
    public async Task Oversized_request_bodies_are_refused()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsync("/api/recovery/proposals/1/reject", Json(new { note = new string('x', 200_000), @operator = "bob" }));

        Assert.Contains(response.StatusCode, new[] { HttpStatusCode.RequestEntityTooLarge });
    }

    [Fact]
    public async Task Hammering_the_diagnosis_endpoint_is_rate_limited_so_it_cannot_fill_the_database_with_reports()
    {
        var client = _factory.CreateClient();
        var api = new ApiTestClient(client);
        await StartFast(api);

        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < 45; i++)
        {
            codes.Add((await client.PostAsync("/api/diagnostics/run", Json(new { }))).StatusCode);
        }

        Assert.Contains(HttpStatusCode.TooManyRequests, codes);
        Assert.True(codes.Count(c => c == HttpStatusCode.Accepted) <= 30, "no more than 30 investigations may start per minute");
    }
}

/// <summary>
/// The built frontend is served by the API in demo mode. A routing change once made the SPA fallback swallow requests for
/// real files (CSS/JS came back as index.html), which no API-level test noticed because they never ask for assets.
/// </summary>
public class StaticFrontendTests : IDisposable
{
    private readonly string _dist = Path.Combine(Path.GetTempPath(), $"hg-dist-{Guid.NewGuid():N}");
    private readonly HandlerGuardFactory _factory = new();

    public StaticFrontendTests()
    {
        Directory.CreateDirectory(Path.Combine(_dist, "assets"));
        File.WriteAllText(Path.Combine(_dist, "index.html"), "<!doctype html><div id=\"root\">spa-shell</div>");
        File.WriteAllText(Path.Combine(_dist, "assets", "app.js"), "export const marker = 'real-javascript-file';");
        File.WriteAllText(Path.Combine(_dist, "assets", "app.css"), "body{color:red}");
        _factory.ExtraSettings["Frontend:DistPath"] = _dist;
    }

    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_dist, recursive: true);
    }

    [Fact]
    public async Task Real_files_are_served_with_their_own_content_and_type_not_the_SPA_shell()
    {
        var client = _factory.CreateClient();

        var js = await client.GetAsync("/assets/app.js");
        var css = await client.GetAsync("/assets/app.css");

        Assert.Equal(HttpStatusCode.OK, js.StatusCode);
        Assert.Contains("real-javascript-file", await js.Content.ReadAsStringAsync());
        Assert.Contains("javascript", js.Content.Headers.ContentType?.MediaType);
        Assert.Equal("text/css", css.Content.Headers.ContentType?.MediaType);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/history/session/3")]
    [InlineData("/some/client/route")]
    public async Task Client_side_routes_get_the_SPA_shell(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("spa-shell", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("/api/does-not-exist")]
    [InlineData("/api/does-not-exist.js")]
    [InlineData("/api")]
    [InlineData("/hubs/nothing")]
    public async Task Unknown_api_and_hub_paths_are_404_problem_responses_never_the_SPA_shell(string path)
    {
        var response = await _factory.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.DoesNotContain("spa-shell", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_missing_asset_is_a_404_not_the_SPA_shell()
    {
        var response = await _factory.CreateClient().GetAsync("/assets/missing.js");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
