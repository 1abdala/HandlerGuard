using HandlerGuard.Infrastructure.Agent;
using HandlerGuard.Infrastructure.Email;
using HandlerGuard.Infrastructure.Monitoring;
using Microsoft.Extensions.Options;

namespace HandlerGuard.Api.Endpoints;

/// <summary>Read-only: incidents are opened and closed by the monitor, and recoveries are approved through /api/recovery.</summary>
public static class IncidentEndpoints
{
    public static IEndpointRouteBuilder MapIncidentEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/incidents");
        g.MapGet("/", async (IncidentStore store, int? limit, CancellationToken ct) => await store.ListAsync(limit ?? 50, ct));
        g.MapGet("/{id:int}", async (int id, IncidentStore store, CancellationToken ct) => await store.GetAsync(id, ct));
        g.MapGet("/status", (IOptions<MonitorOptions> monitor, IModelDiagnoser model, IEmailSender email) => new
        {
            enabled = monitor.Value.Enabled,
            model = model.IsConfigured ? model.Model : null,
            minContextTokens = monitor.Value.MinContextTokens,
            emailConfigured = email.IsConfigured, // never the address or the server
        });
        return app;
    }
}
