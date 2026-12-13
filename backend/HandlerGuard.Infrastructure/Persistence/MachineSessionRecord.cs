namespace HandlerGuard.Infrastructure.Persistence;

/// <summary>One continuous run of the simulated handler (Start → Reset).</summary>
public class MachineSessionRecord
{
    public int Id { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }
}
