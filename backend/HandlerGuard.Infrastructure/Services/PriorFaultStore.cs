using HandlerGuard.Core.Application;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HandlerGuard.Infrastructure.Services;

/// <summary>
/// Supplies fault history from previous sessions to the diagnostic tools. Only observable facts are exposed
/// (component, fault alarm codes, how it was resolved): the injected scenario is bench ground truth and stays hidden.
/// </summary>
public sealed class PriorFaultStore : IPriorFaultStore
{
    private readonly IDbContextFactory<HandlerGuardDbContext> _factory;
    private readonly IMachineContext _context;

    public PriorFaultStore(IDbContextFactory<HandlerGuardDbContext> factory, IMachineContext context)
    {
        _factory = factory;
        _context = context;
    }

    public IReadOnlyList<FaultHistoryEntry> GetRecent(int limit)
    {
        using var db = _factory.CreateDbContext();
        var current = _context.SessionId ?? -1;
        var rows = db.FaultEvents.AsNoTracking()
            .Where(f => f.SessionId != current && f.FaultedAt != null)
            .OrderByDescending(f => f.Id)
            .Take(Math.Clamp(limit, 1, 50))
            .ToList();
        return [.. rows.Select(f => new FaultHistoryEntry(
            f.FaultedAt!.Value,
            f.SessionId,
            "PriorMachineFault",
            f.AffectedComponent,
            f.FaultAlarmCodes,
            $"Machine faulted on {f.AffectedComponent} (alarms: {f.FaultAlarmCodes ?? "n/a"}).",
            f.Resolution))];
    }
}
