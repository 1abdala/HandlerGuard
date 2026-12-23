using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Tests.Monitoring;

/// <summary>What the fake model says: tool calls until it is asked to conclude, then <see cref="Answer"/>.</summary>
internal sealed record ModelScript
{
    public IReadOnlyList<(string Tool, string Args)> Tools { get; init; } = [("GetAlarmHistory", "{}"), ("CompareWithBaseline", "{\"metric\":\"vacuum_hold_kpa\"}")];

    public string Answer { get; init; } = Json("vacuum_leak_pick_arm", "ReplaceVacuumCup", "VAC_LOW is active on the pick arm.");

    public bool NeverStopsCallingTools { get; init; }

    public int StatusCode { get; init; } = 200;

    public TimeSpan Delay { get; init; }

    public int ContextLength { get; init; } = 16384;

    public static string Json(string cause, string action, params string[] evidence) =>
        JsonSerializer.Serialize(new { cause, confidence = "high", evidence, suggestedAction = action, explanation = "The model explains its view." });
}

/// <summary>OpenAI-compatible chat endpoint plus Ollama's /api/ps, driven by a <see cref="ModelScript"/>.</summary>
internal sealed class FakeModelServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly List<JsonNode> _requests;

    private FakeModelServer(WebApplication app, List<JsonNode> requests)
    {
        _app = app;
        _requests = requests;
        Endpoint = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().TrimEnd('/') + "/v1";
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

    /// <summary>Everything the model was ever shown.</summary>
    public string Transcript => string.Join("\n", Requests.Select(r => r["messages"]!.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));

    public static async Task<FakeModelServer> StartAsync(ModelScript script)
    {
        var requests = new List<JsonNode>();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        var app = builder.Build();
        app.Urls.Add("http://127.0.0.1:0");
        app.MapGet("/api/ps", () => Results.Text($"{{\"models\":[{{\"name\":\"fake:1\",\"context_length\":{script.ContextLength}}}]}}", "application/json"));
        app.MapPost("/v1/chat/completions", async (HttpContext http) =>
        {
            var body = (await JsonNode.ParseAsync(http.Request.Body))!;
            lock (requests)
            {
                requests.Add(body);
            }

            await Task.Delay(script.Delay, http.RequestAborted);
            if (script.StatusCode != 200)
            {
                return Results.Text("{\"error\":{\"message\":\"boom\"}}", "application/json", statusCode: script.StatusCode);
            }

            var messages = body["messages"]!.AsArray();
            var mayCall = body["tools"] is JsonArray { Count: > 0 };
            var started = messages.Any(m => m!["role"]!.GetValue<string>() == "tool");
            if (mayCall && (!started || script.NeverStopsCallingTools))
            {
                var calls = script.Tools.Select((t, i) => new { id = $"c{messages.Count}_{i}", type = "function", function = new { name = $"HandlerGuard-{t.Tool}", arguments = t.Args } });
                return Results.Json(Reply(null, calls, "tool_calls"));
            }

            return Results.Json(Reply(mayCall ? "I have enough evidence." : script.Answer, null, "stop"));
        });
        await app.StartAsync();
        return new FakeModelServer(app, requests);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private static object Reply(string? content, object? toolCalls, string finish) => new
    {
        id = "x",
        @object = "chat.completion",
        created = 1,
        model = "fake:1",
        choices = new[] { new { index = 0, message = new { role = "assistant", content, tool_calls = toolCalls }, finish_reason = finish } },
        usage = new { prompt_tokens = 1234, completion_tokens = 10, total_tokens = 1244 },
    };
}
