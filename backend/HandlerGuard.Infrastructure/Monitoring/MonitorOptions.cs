namespace HandlerGuard.Infrastructure.Monitoring;

/// <summary>Bound from <c>Monitor</c> / <c>HANDLERGUARD_Monitor__*</c>.</summary>
public sealed class MonitorOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>A warning must last this long (simulated seconds) before it becomes an incident.</summary>
    public double ConfirmSimSeconds { get; set; } = 2;

    /// <summary>An incident without a recovery closes after this long without any signal (simulated seconds).</summary>
    public double ClearSimSeconds { get; set; } = 15;

    /// <summary>After an incident closes, new warnings from the same place are ignored for this long (real seconds).</summary>
    public double CooldownSeconds { get; set; } = 300;

    public int MaxToolCalls { get; set; } = 8;

    public int ModelTimeoutSeconds { get; set; } = 120;

    /// <summary>Below this context size a model may silently lose the start of the conversation.</summary>
    public int MinContextTokens { get; set; } = 8192;
}
