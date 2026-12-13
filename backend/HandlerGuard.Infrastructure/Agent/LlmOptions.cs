namespace HandlerGuard.Infrastructure.Agent;

/// <summary>
/// OpenAI-compatible chat endpoint (OpenAI, Azure-compatible gateways, Ollama at http://localhost:11434/v1, ...).
/// Bound from <c>Llm</c> / <c>HANDLERGUARD_Llm__*</c>. Leave empty to run with deterministic diagnostics only.
/// </summary>
public sealed class LlmOptions
{
    public string? Endpoint { get; set; }

    public string? Model { get; set; }

    public string? ApiKey { get; set; }

    public int TimeoutSeconds { get; set; } = 60;

    public bool IsConfigured => !string.IsNullOrWhiteSpace(Endpoint) && !string.IsNullOrWhiteSpace(Model);
}
