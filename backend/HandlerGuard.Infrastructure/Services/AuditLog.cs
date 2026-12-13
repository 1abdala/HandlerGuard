using HandlerGuard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Infrastructure.Services;

public interface IAuditLog
{
    Task WriteAsync(string actor, string action, string entityType, string? entityId, int? sessionId, string? details, CancellationToken ct = default);
}

/// <summary>Append-only audit trail of operator, agent and system actions.</summary>
public sealed class AuditLog : IAuditLog
{
    private readonly IDbContextFactory<HandlerGuardDbContext> _factory;
    private readonly TimeProvider _time;
    private readonly ILogger<AuditLog> _logger;

    public AuditLog(IDbContextFactory<HandlerGuardDbContext> factory, TimeProvider time, ILogger<AuditLog> logger)
    {
        _factory = factory;
        _time = time;
        _logger = logger;
    }

    public async Task WriteAsync(string actor, string action, string entityType, string? entityId, int? sessionId, string? details, CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.AuditLog.Add(new AuditLogRecord
        {
            Timestamp = _time.GetUtcNow(),
            Actor = actor,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            SessionId = sessionId,
            Details = details,
        });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        _logger.LogInformation("AUDIT {Actor} {Action} {EntityType} {EntityId}", actor, action, entityType, entityId);
    }
}
