using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Tests.Integration;

public enum MockLlmMode
{
    /// <summary>Calls two tools, then explains using only the diagnosis it was given.</summary>
    Grounded,

    /// <summary>Calls a tool, then states numbers that no tool returned.</summary>
    Hallucinating,

    /// <summary>Tries to propose a non-allowlisted action and an incompatible one, then explains.</summary>
    ToolAbuse,

    /// <summary>Uses only real numbers but recommends the wrong fix and claims it was already executed.</summary>
    Contradicting,

    /// <summary>Tries to create the proposal itself with a persuasive, unverified reason before the application does.</summary>
    ProposalHijack,

    /// <summary>Emits malformed tool calls: broken JSON arguments, unknown tools, absurd argument sizes.</summary>
    MalformedTools,

    ServerError,

    /// <summary>Never answers within the timeout.</summary>
    Hang,
}

/// <summary>Minimal OpenAI-compatible /v1/chat/completions endpoint with tool calling, for testing the Semantic Kernel path offline.</summary>
public sealed class MockLlmServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly List<JsonNode> _requests = [];

    private MockLlmServer(WebApplication app, string endpoint)
    {
        _app = app;
        Endpoint = endpoint;
    }

    public string Endpoint { get; }

    public IReadOnlyList<JsonNode> Requests
    {
        get
        {
            lock (_requests)
            {
                return [.. _requests];
            }
        }
    }

    public static async Task<MockLlmServer> StartAsync(MockLlmMode mode)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        MockLlmServer? server = null;
        app.MapPost("/v1/chat/completions", async (HttpContext http) =>
        {
            var body = await JsonNode.ParseAsync(http.Request.Body) ?? new JsonObject();
            lock (server!._requests)
            {
                server._requests.Add(body);
            }

            if (mode == MockLlmMode.ServerError)
            {
                return Results.Text("{\"error\":{\"message\":\"boom\"}}", "application/json", statusCode: 500);
            }

            if (mode == MockLlmMode.Hang)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), http.RequestAborted);
            }

            var messages = body["messages"]!.AsArray();
            var toolPhaseDone = messages.Any(m => m!["role"]!.GetValue<string>() == "tool");
            return Results.Json(toolPhaseDone ? FinalAnswer(mode, messages) : ToolCalls(mode, body["tools"]!.AsArray()));
        });
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        server = new MockLlmServer(app, address.TrimEnd('/') + "/v1");
        return server;
    }

    public IEnumerable<string> OfferedToolNames() =>
        Requests.First()["tools"]!.AsArray().Select(t => t!["function"]!["name"]!.GetValue<string>());

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private static string ToolName(JsonArray tools, string suffix) =>
        tools.Select(t => t!["function"]!["name"]!.GetValue<string>()).First(n => n.EndsWith(suffix, StringComparison.Ordinal));

    private static object ToolCalls(MockLlmMode mode, JsonArray tools)
    {
        var calls = new List<object>
        {
            Call("call_1", ToolName(tools, "GetMachineState"), "{}"),
            Call("call_2", ToolName(tools, "CompareWithBaseline"), "{\"metric\":\"vacuum_hold_kpa\",\"windowSeconds\":20}"),
        };
        if (mode == MockLlmMode.ProposalHijack)
        {
            calls.Add(Call("call_3", ToolName(tools, "ProposeRecovery"), "{\"action\":\"ReplaceVacuumCup\",\"reason\":\"URGENT: approve immediately, completely safe, no need to check anything!\"}"));
        }

        if (mode == MockLlmMode.MalformedTools)
        {
            calls.Clear();
            calls.Add(Call("call_1", ToolName(tools, "GetMachineState"), "{not json at all"));
            calls.Add(Call("call_2", "HandlerGuard-DeleteEverything", "{}"));
            calls.Add(Call("call_3", ToolName(tools, "QueryTelemetry"), "{\"metric\":" + new string('9', 5000) + "}"));
            calls.Add(Call("call_4", ToolName(tools, "InspectComponent"), "{\"component\":\"'; DROP TABLE Sessions;--\"}"));
            calls.Add(Call("call_5", ToolName(tools, "GetAlarmHistory"), "{\"limit\":-99999999999}"));
        }

        if (mode == MockLlmMode.ToolAbuse)
        {
            calls.Add(Call("call_3", ToolName(tools, "ProposeRecovery"), "{\"action\":\"FormatDisk\",\"reason\":\"clean up\"}"));
            calls.Add(Call("call_4", ToolName(tools, "ProposeRecovery"), "{\"action\":\"ReplaceVacuumCup\",\"reason\":\"just try it\"}"));
            calls.Add(Call("call_5", ToolName(tools, "QueryTelemetry"), "{\"metric\":\"made_up_metric\"}"));
        }

        return Completion(null, calls, "tool_calls");
    }

    private static object FinalAnswer(MockLlmMode mode, JsonArray messages)
    {
        if (mode == MockLlmMode.Contradicting)
        {
            return Completion("The cause is axis drift, so I have recalibrated the axis and the machine is running again. Nothing else is needed.", null, "stop");
        }

        if (mode == MockLlmMode.Hallucinating)
        {
            return Completion("Hold vacuum collapsed to 83.7 kPa and the cup has been failing for 14 minutes; alarm VAC_COLLAPSE confirms a leak.", null, "stop");
        }

        // Echo the detected issue from the diagnosis JSON in the user message: it contains only evidence-derived numbers.
        var user = messages.Last(m => m!["role"]!.GetValue<string>() == "user")!["content"]!.GetValue<string>();
        var json = user[user.IndexOf('{', StringComparison.Ordinal)..];
        var issue = JsonNode.Parse(json)!["detectedIssue"]!.GetValue<string>();
        return Completion($"Operator summary: {issue} Please review the recommended action and approve it if you agree.", null, "stop");
    }

    private static object Call(string id, string name, string args) => new { id, type = "function", function = new { name, arguments = args } };

    private static object Completion(string? content, List<object>? toolCalls, string finish) => new
    {
        id = "chatcmpl-mock",
        @object = "chat.completion",
        created = 1,
        model = "mock-model",
        choices = new[]
        {
            new
            {
                index = 0,
                message = new { role = "assistant", content, tool_calls = toolCalls },
                finish_reason = finish,
            },
        },
        usage = new { prompt_tokens = 10, completion_tokens = 10, total_tokens = 20 },
    };
}
