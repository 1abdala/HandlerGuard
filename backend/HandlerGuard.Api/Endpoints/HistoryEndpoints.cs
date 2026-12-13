using HandlerGuard.Infrastructure.Services;

namespace HandlerGuard.Api.Endpoints;

public static class HistoryEndpoints
{
    public static IEndpointRouteBuilder MapHistoryEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/history");
        g.MapGet("/sessions", async (HistoryService h, int? limit, CancellationToken ct) => await h.ListSessionsAsync(limit ?? 50, ct));
        g.MapGet("/sessions/{id:int}", async (int id, HistoryService h, CancellationToken ct) => await h.GetSessionAsync(id, ct));
        g.MapGet("/audit", async (HistoryService h, int? sessionId, string? entityType, string? entityId, int? limit, CancellationToken ct) =>
            await h.AuditAsync(sessionId, entityType, entityId, limit ?? 100, ct));
        return app;
    }
}
