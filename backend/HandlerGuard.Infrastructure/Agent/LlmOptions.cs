namespace HandlerGuard.Infrastructure.Agent;

/// <summary>
/// OpenAI-compatible chat endpoint (OpenAI, Azure-compatible gateways, Ollama at http://localhost:11434/v1, ...).
/// Bound from <c>Llm</c> / <c>HANDLERGUARD_Llm__*</c>. Leave empty to run with deterministic diagnostics only.
/// </summary>
public sealed class LlmOptions
{
    public const string DefaultModel = "qwen3:4b";

    private string? _model;

    public string? Endpoint { get; set; }

    /// <summary>Defaults to <see cref="DefaultModel"/> when only an endpoint is set.</summary>
    public string? Model
    {
        get => string.IsNullOrWhiteSpace(_model) && !string.IsNullOrWhiteSpace(Endpoint) ? DefaultModel : _model;
        set => _model = value;
    }

    public string? ApiKey { get; set; }

    public int TimeoutSeconds { get; set; } = 60;

    /// <summary>Sent as <c>reasoning_effort</c> when set. "none" turns the thinking phase of models such as qwen3 off.</summary>
    public string? ReasoningEffort { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Endpoint) && !string.IsNullOrWhiteSpace(Model);
}
