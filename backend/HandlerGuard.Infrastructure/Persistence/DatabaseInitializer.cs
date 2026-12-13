using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Infrastructure.Persistence;

/// <summary>Applies EF Core migrations at start-up. Never drops or recreates existing data.</summary>
public class DatabaseInitializer
{
    private readonly IDbContextFactory<HandlerGuardDbContext> _factory;
    private readonly ILogger<DatabaseInitializer> _logger;

    public DatabaseInitializer(IDbContextFactory<HandlerGuardDbContext> factory, ILogger<DatabaseInitializer> logger)
    {
        _factory = factory;
        _logger = logger;
    }

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToList();
        if (pending.Count > 0)
        {
            _logger.LogInformation("Applying {Count} pending migration(s): {Names}", pending.Count, string.Join(", ", pending));
        }

        await db.Database.MigrateAsync(ct);
    }

    public async Task<bool> CanConnectAsync(CancellationToken ct = default)
    {
        await using var db = await _factory.CreateDbContextAsync(ct);
        return await db.Database.CanConnectAsync(ct);
    }
}
