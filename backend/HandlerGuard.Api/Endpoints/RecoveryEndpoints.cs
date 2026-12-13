using HandlerGuard.Core.Recovery;
using HandlerGuard.Infrastructure.Services;

namespace HandlerGuard.Api.Endpoints;

public sealed record ApproveRequest(string? Action, string? Operator);

public sealed record RejectRequest(string? Note, string? Operator);

public static class RecoveryEndpoints
{
    public static IEndpointRouteBuilder MapRecoveryEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/recovery");

        g.MapGet("/allowlist", () => RecoveryPolicy.Allowlist.Select(a => new
        {
            action = a.Action.ToString(),
            name = a.DisplayName,
            description = a.Description,
            risk = a.Risk,
            applicableAlarmCodes = a.ApplicableAlarmCodes,
            steps = a.Steps.Select(s => new { name = s.Name, durationSec = s.DurationSec }),
        }));

        g.MapGet("/proposals", async (RecoveryService service, int? sessionId, string? status, int? limit, CancellationToken ct) =>
            await service.ListAsync(sessionId, status, limit ?? 50, ct));

        g.MapGet("/proposals/{id:int}", async (int id, RecoveryService service, CancellationToken ct) => await service.GetAsync(id, ct));

        g.MapPost("/proposals/{id:int}/approve", async (int id, ApproveRequest body, HttpContext http, RecoveryService service, CancellationToken ct) =>
            await service.ApproveAsync(id, body.Action, OperatorContext.Require(http, body.Operator), ct));

        g.MapPost("/proposals/{id:int}/reject", async (int id, RejectRequest body, HttpContext http, RecoveryService service, CancellationToken ct) =>
            await service.RejectAsync(id, body.Note, OperatorContext.Require(http, body.Operator), ct));

        return app;
    }
}
