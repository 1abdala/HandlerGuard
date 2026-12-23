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

/// <summary>What happens to an incident for every kind of model answer, including none.</summary>
public class IncidentModelTests
{
    [Fact]
    public async Task The_email_does_not_wait_for_a_slow_model_and_a_late_agreement_sends_nothing_more()
    {
        await using var smtp = new FakeSmtpServer();
        await using var model = await FakeModelServer.StartAsync(new ModelScript { Delay = TimeSpan.FromSeconds(2) });
        using var app = new App(model.Endpoint, smtp);

        await StartFast(app.Api);
        await FaultMachine(app.Api, "VacuumLeak");
        var early = await app.WaitAsync(x => Status(x, "email") == "Sent");
        Assert.Equal("Pending", early.GetProperty("comparison").GetString());
        Assert.Contains("Not finished yet", smtp.Messages[0].TextBody!);
        Assert.Contains("Diagnosis by the rules", smtp.Messages[0].TextBody!);

        var i = await app.SettledAsync();

        Assert.Equal("Agree", i.GetProperty("comparison").GetString());
        Assert.Equal("None", Status(i, "disagreement"));
        Assert.DoesNotContain(smtp.Messages, m => m.Subject!.Contains("disagrees", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_late_disagreement_sends_exactly_one_more_email()
    {
        await using var smtp = new FakeSmtpServer();
        await using var model = await FakeModelServer.StartAsync(new ModelScript { Delay = TimeSpan.FromSeconds(3), Answer = ModelScript.Json("axis_positioning_drift", "RecalibrateAxis", "VAC_LOW is active.") });
        using var app = new App(model.Endpoint, smtp);

        var i = await app.FaultAsync("VacuumLeak");
        i = await app.WaitAsync(x => Status(x, "disagreement") == "Sent");

        var mail = Assert.Single(smtp.Messages, m => m.TextBody!.Contains("PLEASE CHECK", StringComparison.Ordinal));
        Assert.Contains("the language model disagrees with the rules", mail.Subject);
        Assert.Same(mail, smtp.Messages[^1]);
        Assert.Contains("axis_positioning_drift", mail.TextBody);
        Assert.Contains("Replace the vacuum cup", mail.TextBody);
        Assert.DoesNotMatch("https?:|www\\.|href|localhost", mail.ToString());
        Assert.True(i.GetProperty("needsReview").GetBoolean());
        await AssertNothingExecuted(app.Api);
    }

    [Fact]
    public async Task When_the_two_disagree_a_person_is_asked_and_the_rules_still_decide_the_proposal()
    {
        await using var smtp = new FakeSmtpServer();
        await using var model = await FakeModelServer.StartAsync(new ModelScript { Answer = ModelScript.Json("axis_positioning_drift", "RecalibrateAxis", "VAC_LOW is active.") });
        using var app = new App(model.Endpoint, smtp);

        var i = await app.FaultAsync("VacuumLeak");

        Assert.Equal("Disagree", i.GetProperty("comparison").GetString());
        Assert.True(i.GetProperty("needsReview").GetBoolean());
        Assert.Contains(smtp.Messages, m => m.TextBody!.Contains("PLEASE CHECK: the rules and the language model disagree", StringComparison.Ordinal));
        Assert.InRange(smtp.Messages.Count, 1, 3);
        await AssertNothingExecuted(app.Api);
        Assert.Equal("ReplaceVacuumCup", (await app.Api.GetAsync("/api/recovery/proposals"))[0].GetProperty("action").GetString());
    }

    [Fact]
    public async Task Unknown_is_shown_as_unsure()
    {
        await using var model = await FakeModelServer.StartAsync(new ModelScript { Answer = ModelScript.Json("unknown", "ManualInspection") });
        using var app = new App(model.Endpoint, null);

        var i = await app.FaultAsync("AxisDrift");

        Assert.Equal("ModelUnsure", i.GetProperty("comparison").GetString());
        Assert.Equal("axis_positioning_drift", i.GetProperty("rules").GetProperty("cause").GetString());
        Assert.Equal("NotConfigured", Status(i, "email"));
    }

    [Theory]
    [InlineData("unreachable", "Unavailable")]
    [InlineData("error", "Unavailable")]
    [InlineData("slow", "TimedOut")]
    [InlineData("invalid", "Invalid")]
    [InlineData("none", "NotConfigured")]
    public async Task Without_a_usable_model_answer_the_rules_carry_on_alone(string problem, string expected)
    {
        await using var smtp = new FakeSmtpServer();
        await using var model = await FakeModelServer.StartAsync(problem switch
        {
            "error" => new ModelScript { StatusCode = 400 },
            "slow" => new ModelScript { Delay = TimeSpan.FromSeconds(60) },
            _ => new ModelScript { Answer = "Sorry, probably the cup?" },
        });
        using var app = new App(problem switch { "none" => null, "unreachable" => "http://127.0.0.1:9/v1", _ => model.Endpoint }, smtp, modelTimeout: 5);

        var i = await app.FaultAsync("VacuumLeak");

        Assert.Equal(expected, i.GetProperty("model").GetProperty("status").GetString());
        Assert.Equal("RulesOnly", i.GetProperty("comparison").GetString());
        Assert.Equal("vacuum_leak_pick_arm", i.GetProperty("rules").GetProperty("cause").GetString());
        Assert.Equal("Sent", Status(i, "email"));
        Assert.Equal("None", Status(i, "disagreement"));
        Assert.Contains("Diagnosis by the rules", smtp.Messages[0].TextBody!);
        Assert.DoesNotContain(smtp.Messages, m => m.Subject!.Contains("disagrees", StringComparison.Ordinal));
        await AssertNothingExecuted(app.Api);
    }

    [Fact]
    public async Task A_model_that_never_stops_calling_tools_is_cut_off()
    {
        await using var model = await FakeModelServer.StartAsync(new ModelScript { NeverStopsCallingTools = true });
        using var app = new App(model.Endpoint, null);

        var i = await app.FaultAsync("VacuumLeak");

        Assert.Equal(8, i.GetProperty("model").GetProperty("toolCalls").GetInt32());
        Assert.Equal("Completed", i.GetProperty("model").GetProperty("status").GetString());
        Assert.Equal(5, model.Requests.Count); // four rounds of two calls, then the conclusion
    }
}
