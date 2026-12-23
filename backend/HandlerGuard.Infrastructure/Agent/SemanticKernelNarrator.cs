using System.Text.Json;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;

namespace HandlerGuard.Infrastructure.Agent;

public sealed record NarrationResult(string? Text, string? Error);

public interface ILlmNarrator
{
    bool IsConfigured { get; }

    string? Model { get; }

    /// <summary>Asks the LLM to explain the (already computed) report, optionally calling the diagnostic tools.</summary>
    Task<NarrationResult> NarrateAsync(DiagnosticReport report, DiagnosticToolbox toolbox, CancellationToken ct);
}

/// <summary>Narrator used when no LLM is configured.</summary>
public sealed class NullNarrator : ILlmNarrator
{
    public bool IsConfigured => false;

    public string? Model => null;

    public Task<NarrationResult> NarrateAsync(DiagnosticReport report, DiagnosticToolbox toolbox, CancellationToken ct) =>
        Task.FromResult(new NarrationResult(null, "LLM not configured."));
}

/// <summary>
/// Uses Microsoft Semantic Kernel with automatic function calling against an OpenAI-compatible endpoint. The model
/// only writes prose; the structured report, evidence and proposals all come from deterministic backend code.
/// </summary>
public sealed class SemanticKernelNarrator : ILlmNarrator
{
    private const string SystemPrompt = """
        You are the diagnostic assistant of HandlerGuard, a simulated semiconductor test handler. You explain a diagnosis to a machine operator.
        Rules:
        - The structured diagnosis below was produced by deterministic rules from real telemetry. Do not contradict it.
        - You may call the provided tools to check evidence. Only state numbers, alarm codes and facts that appear in the diagnosis or in tool results. Never invent measurements, alarms or test results.
        - If the evidence is insufficient or ambiguous, say so plainly.
        - Never claim an action was executed. You can only recommend; a human operator must approve any recovery.
        - Write 1-3 short sentences of plain text saying why the evidence points to this cause. The measurements, alarms and recommended action are shown next to your text, so do not list them again. No markdown, no chain-of-thought.
        """;

    private readonly LlmOptions _options;
    private readonly IHttpClientFactory _http;
    private readonly ILogger<SemanticKernelNarrator> _logger;

    public SemanticKernelNarrator(IOptions<LlmOptions> options, IHttpClientFactory http, ILogger<SemanticKernelNarrator> logger)
    {
        _options = options.Value;
        _http = http;
        _logger = logger;
    }

    public bool IsConfigured => _options.IsConfigured;

    public string? Model => _options.Model;

    public async Task<NarrationResult> NarrateAsync(DiagnosticReport report, DiagnosticToolbox toolbox, CancellationToken ct)
    {
        if (!IsConfigured)
        {
            return new NarrationResult(null, "LLM not configured.");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 5, 600)));
        try
        {
            var client = _http.CreateClient(nameof(SemanticKernelNarrator));
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 5, 600) + 5);
            var builder = Kernel.CreateBuilder();
#pragma warning disable SKEXP0010 // OpenAI-compatible custom endpoint overload
            builder.AddOpenAIChatCompletion(_options.Model!, new Uri(NormalizeEndpoint(_options.Endpoint!)), string.IsNullOrWhiteSpace(_options.ApiKey) ? "not-needed" : _options.ApiKey, httpClient: client);
#pragma warning restore SKEXP0010
            builder.Plugins.AddFromObject(new DiagnosticPlugin(toolbox), "HandlerGuard");
            var kernel = builder.Build();

            var history = new ChatHistory(SystemPrompt);
            history.AddUserMessage(
                "Explain this diagnosis to the operator. You may call tools to verify details.\n\nDiagnosis (JSON):\n" +
                JsonSerializer.Serialize(Compact(report), Json.Options));

            var settings = new OpenAIPromptExecutionSettings
            {
                FunctionChoiceBehavior = FunctionChoiceBehavior.Auto(),
                Temperature = 0.1,
                MaxTokens = 600,
            };
            var chat = kernel.GetRequiredService<IChatCompletionService>();
            var answer = await chat.GetChatMessageContentAsync(history, settings, kernel, cts.Token).ConfigureAwait(false);
            var text = answer.Content?.Trim();
            return string.IsNullOrWhiteSpace(text) ? new NarrationResult(null, "The model returned an empty answer.") : new NarrationResult(text, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "LLM narration failed; falling back to the deterministic explanation");
            return new NarrationResult(null, ex is OperationCanceledException ? "The LLM request timed out." : $"LLM request failed: {ex.GetBaseException().Message}");
        }
    }

    /// <summary>The OpenAI client appends /chat/completions, so the configured endpoint must be the API root (e.g. http://localhost:11434/v1).</summary>
    private static string NormalizeEndpoint(string endpoint) => endpoint.Trim().TrimEnd('/');

    private static object Compact(DiagnosticReport r) => new
    {
        verdict = r.Verdict,
        detectedIssue = r.DetectedIssue,
        suspectedRootCause = r.SuspectedRootCause,
        confidence = r.Confidence,
        affectedComponent = r.AffectedComponent,
        evidence = r.Evidence.Where(e => e.Supports == "supports").Select(e => e.Observation),
        ruledOut = r.Evidence.Where(e => e.Supports == "ruled_out").Select(e => e.Observation),
        alarms = r.RelevantAlarms.Select(a => new { a.Code, a.Severity, a.Message }),
        recommendedActions = r.RecommendedActions,
        operationalImpact = r.OperationalImpact,
        limitations = r.Limitations,
    };
}
