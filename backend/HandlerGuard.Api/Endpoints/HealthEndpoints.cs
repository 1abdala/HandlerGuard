using System.Reflection;
using HandlerGuard.Infrastructure.Agent;
using HandlerGuard.Infrastructure.Persistence;
using Microsoft.Extensions.Options;

namespace HandlerGuard.Api.Endpoints;

public static class HealthEndpoints
{
    public static IEndpointRouteBuilder MapHealthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/health", async (DatabaseInitializer db, IOptions<LlmOptions> llm, CancellationToken ct) =>
        {
            var dbOk = false;
            try
            {
                dbOk = await db.CanConnectAsync(ct);
            }
            catch (Exception)
            {
                // Reported as database=false below; details are in the server log when it matters.
            }

            var version = typeof(HealthEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
            var health = new HealthResponse(
                dbOk ? "ok" : "degraded",
                version.Split('+')[0],
                DateTimeOffset.UtcNow,
                dbOk,
                llm.Value.IsConfigured);
            return Results.Json(health, statusCode: dbOk ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
        });
        return app;
    }
}

public sealed record HealthResponse(string Status, string Version, DateTimeOffset ServerTime, bool Database, bool LlmConfigured);
