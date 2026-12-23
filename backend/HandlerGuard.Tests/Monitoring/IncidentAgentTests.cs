using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Infrastructure.Agent;
using HandlerGuard.Infrastructure.Email;
using HandlerGuard.Tests.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using static HandlerGuard.Tests.Integration.WorkflowTestKit;
using static HandlerGuard.Tests.Monitoring.IncidentTestKit;

namespace HandlerGuard.Tests.Monitoring;

/// <summary>Incident life cycle, email and backend errors.</summary>
public class IncidentAgentTests
{
    [Fact]
    public async Task A_fault_gives_one_incident_with_both_diagnoses_one_email_and_one_follow_up()
    {
        await using var smtp = new FakeSmtpServer();
        await using var model = await FakeModelServer.StartAsync(new ModelScript());
        using var app = new App(model.Endpoint, smtp);

        var i = await app.FaultAsync("VacuumLeak");

        Assert.Equal(1, (await app.Api.GetAsync("/api/incidents")).GetArrayLength());
        Assert.Equal("vacuum_leak_pick_arm", i.GetProperty("rules").GetProperty("cause").GetString());
        Assert.Equal("vacuum_leak_pick_arm", i.GetProperty("model").GetProperty("cause").GetString());
        Assert.Equal("Agree", i.GetProperty("comparison").GetString());
        Assert.False(i.GetProperty("needsReview").GetBoolean());
        Assert.Equal(2, i.GetProperty("model").GetProperty("toolCalls").GetInt32());
        Assert.Equal(16384, i.GetProperty("model").GetProperty("contextLength").GetInt32());
        Assert.Equal(1234, i.GetProperty("model").GetProperty("maxPromptTokens").GetInt32());

        // Warning first, then exactly one follow-up for the fault, although several alarms were raised.
        Assert.Equal(("Sent", "Sent"), (Status(i, "email"), Status(i, "followUp")));
        Assert.Collection(
            smtp.Messages,
            first => Assert.Contains("Early warning", first.Subject),
            second => Assert.Contains("now a machine fault", second.Subject));
        var body = smtp.Messages[1].TextBody;
        Assert.Contains("SIMULATED", body);
        Assert.Contains("Diagnosis by the rules", body);
        Assert.Contains("Diagnosis by the language model", body);
        Assert.Contains("Replace the vacuum cup", body);
        Assert.Contains("until you approve it in the HandlerGuard application", body);
        Assert.All(smtp.Messages, m => Assert.DoesNotMatch(new Regex("https?:|www\\.|href|localhost", RegexOptions.IgnoreCase), m.ToString()));
        await AssertNothingExecuted(app.Api);
    }

    [Theory]
    [InlineData("refused")]
    [InlineData("login")]
    [InlineData("down")]
    public async Task A_failed_email_is_shown_and_does_not_stop_the_monitor(string problem)
    {
        await using var smtp = new FakeSmtpServer { RefuseRecipient = problem == "refused" ? "550 no such user" : null, RefuseLogin = problem == "login" };
        using var app = new App(null, null, services: s => s.AddSingleton(Options.Create(new EmailOptions { Host = "127.0.0.1", Port = problem == "down" ? 9 : smtp.Port, Security = EmailSecurity.None, Username = "user@example.test", Password = Password, From = "a@example.test", To = "b@example.test", TimeoutSeconds = 2 })));

        var i = await app.FaultAsync("VacuumLeak");
        Assert.Equal("Failed", Status(i, "email"));
        Assert.NotNull(i.GetProperty("email").GetProperty("error").GetString());

        // Still watching: after a reset the next fault is a new incident.
        await app.Api.PostAsync("/api/simulation/reset");
        var closed = await app.WaitAsync(x => x.GetProperty("status").GetString() == "Closed");
        Assert.Equal("Simulation reset", closed.GetProperty("closeReason").GetString());
        await StartFast(app.Api);
        await app.Api.PostAsync("/api/faults/inject", new { type = "VisionTimeout", recoveryFailsOnce = false });
        var next = await app.WaitAsync(x => x.GetProperty("id").GetInt32() != i.GetProperty("id").GetInt32() && x.GetProperty("rules").ValueKind == JsonValueKind.Object);
        Assert.Equal("vision_inspection_timeout", next.GetProperty("rules").GetProperty("cause").GetString());
    }

    [Fact]
    public async Task Approval_in_the_app_recovers_the_machine_and_closes_the_incident()
    {
        await using var smtp = new FakeSmtpServer();
        using var app = new App(null, smtp);
        var i = await app.FaultAsync("VacuumLeak");
        var proposal = i.GetProperty("proposalId").GetInt32();

        await app.Api.PostAsync($"/api/recovery/proposals/{proposal}/approve", new { action = "ReplaceVacuumCup", @operator = "tester" });
        await WaitForProposal(app.Api, proposal, "Succeeded");

        var closed = await app.WaitAsync(x => x.GetProperty("status").GetString() == "Closed");
        Assert.Equal("Recovery completed", closed.GetProperty("closeReason").GetString());
        Assert.Equal(2, smtp.Messages.Count); // closing sends nothing
    }

    [Fact]
    public async Task A_failed_recovery_stays_the_same_incident_and_gets_a_new_proposal_without_more_mail()
    {
        await using var smtp = new FakeSmtpServer();
        using var app = new App(null, smtp);
        await StartFast(app.Api);
        await FaultMachine(app.Api, "AxisDrift", recoveryFailsOnce: true);
        var i = await app.SettledAsync();
        var first = i.GetProperty("proposalId").GetInt32();

        await app.Api.PostAsync($"/api/recovery/proposals/{first}/approve", new { action = "RecalibrateAxis", @operator = "tester" });
        await WaitForProposal(app.Api, first, "Failed");

        var again = await app.WaitAsync(x => x.GetProperty("proposalId").GetInt32() != first);
        Assert.Equal(i.GetProperty("id").GetInt32(), again.GetProperty("id").GetInt32());
        Assert.Equal("Open", again.GetProperty("status").GetString());
        Assert.Equal("Faulted", await app.Api.StateAsync());
        Assert.Equal(2, smtp.Messages.Count);
    }

    [Fact]
    public async Task Repeated_backend_errors_are_one_incident_that_carries_only_the_error_type()
    {
        await using var smtp = new FakeSmtpServer();
        await using var model = await FakeModelServer.StartAsync(new ModelScript { Answer = ModelScript.Json("unknown", "ManualInspection") });
        using var app = new App(model.Endpoint, smtp);
        await StartFast(app.Api);
        var log = app.Factory.Services.GetRequiredService<ILoggerFactory>().CreateLogger("HandlerGuard.Api.Something");
        for (var n = 0; n < 3; n++)
        {
            log.LogError(new InvalidOperationException("private detail 4711"), "message with private detail 4711");
        }

        var i = await app.WaitAsync(x => Status(x, "email") == "Sent" && x.GetProperty("comparison").GetString() != "Pending");

        Assert.Equal("Backend", i.GetProperty("kind").GetString());
        var signal = Assert.Single(i.GetProperty("signals").EnumerateArray());
        Assert.Equal(("InvalidOperationException", 3), (signal.GetProperty("code").GetString(), signal.GetProperty("count").GetInt32()));
        Assert.True(i.GetProperty("needsReview").GetBoolean());
        Assert.Contains("InvalidOperationException x3", model.Transcript);
        Assert.DoesNotContain("4711", i + model.Transcript + smtp.Messages[0].TextBody);
        Assert.Single(smtp.Messages);
        Assert.Equal(1, (await app.Api.GetAsync("/api/incidents")).GetArrayLength());
    }

    [Fact]
    public async Task An_incident_cut_off_by_a_shutdown_is_closed_on_the_next_start()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hg-incident-{Guid.NewGuid():N}.db");
        await using var model = await FakeModelServer.StartAsync(new ModelScript { Delay = TimeSpan.FromSeconds(60) });

        // A mail server that accepts the connection and never answers, so the email is still pending at shutdown.
        using var silent = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        silent.Start();
        var port = ((System.Net.IPEndPoint)silent.LocalEndpoint).Port;
        using (var first = new HandlerGuardFactory(path) { KeepDatabase = true })
        {
            first.ExtraSettings["Monitor:Enabled"] = "true";
            first.ExtraSettings["Llm:Endpoint"] = model.Endpoint;
            first.ConfigureServices = s => s.AddSingleton(Options.Create(new EmailOptions { Host = "127.0.0.1", Port = port, Security = EmailSecurity.None, From = "a@example.test", To = "b@example.test", TimeoutSeconds = 60 }));
            var api = new ApiTestClient(first.CreateClient());
            await StartFast(api);
            await FaultMachine(api, "VacuumLeak");
        }

        using var second = new HandlerGuardFactory(path);
        second.ExtraSettings["Monitor:Enabled"] = "true";
        second.ConfigureServices = s => s.AddSingleton(Options.Create(new EmailOptions()));
        var client = new ApiTestClient(second.CreateClient());
        JsonElement i = default;
        for (var n = 0; n < 100; n++)
        {
            i = (await client.GetAsync("/api/incidents"))[0];
            if (i.GetProperty("status").GetString() == "Closed")
            {
                break;
            }

            await Task.Delay(50);
        }

        Assert.StartsWith("Interrupted", i.GetProperty("closeReason").GetString());
        Assert.Equal("RulesOnly", i.GetProperty("comparison").GetString());
        Assert.Equal("Failed", Status(i, "email"));
    }
}
