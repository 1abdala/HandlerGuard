using HandlerGuard.Core.Common;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Infrastructure.Agent;
using HandlerGuard.Infrastructure.Services;
using Microsoft.Extensions.Options;

namespace HandlerGuard.Api.Endpoints;

public sealed record RunDiagnosisRequest(string? Operator);

public static class DiagnosticsEndpoints
{
    public const string RateLimitPolicy = "diagnosis";

    private static readonly (string Name, string Description)[] Tools =
    [
        ("GetMachineState", "Current state, mode, component statuses, counters"),
        ("QueryTelemetry", "Statistics and trend of a metric over a time window"),
        ("GetAlarmHistory", "Active and past alarms"),
        ("CompareWithBaseline", "Recent value vs baseline and thresholds"),
        ("InspectComponent", "Alarms, metrics and events of one component"),
        ("GetFaultHistory", "Earlier machine faults and recoveries"),
        ("GenerateDiagnosticReport", "Deterministic root-cause analysis of all evidence"),
        ("ProposeRecovery", "Create a pending proposal (operator must approve)"),
    ];

    public static IEndpointRouteBuilder MapDiagnosticsEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/diagnostics");

        g.MapGet("/status", (ILlmNarrator narrator) => new
        {
            mode = narrator.IsConfigured ? "LlmAssisted" : "Deterministic",
            llmConfigured = narrator.IsConfigured,
            model = narrator.Model,
            tools = Tools.Select(t => new { name = t.Name, description = t.Description }),
        });

        g.MapPost("/run", (RunDiagnosisRequest? body, HttpContext http, InvestigationService service) =>
        {
            var run = service.Start(OperatorContext.Name(http, body?.Operator));
            return Results.Accepted($"/api/diagnostics/investigations/{run.Id}", DiagnosticAgent.ToView(run));
        }).RequireRateLimiting(RateLimitPolicy);

        g.MapGet("/investigations/latest", (InvestigationService service) =>
            service.Latest() is { } run ? Results.Ok(DiagnosticAgent.ToView(run)) : Results.NoContent());

        g.MapGet("/investigations/{id}", (string id, InvestigationService service) => DiagnosticAgent.ToView(service.Get(id)));

        g.MapGet("/reports", async (ReportStore store, int? sessionId, int? limit, CancellationToken ct) =>
            await store.ListAsync(sessionId, limit ?? 50, ct));

        g.MapGet("/reports/{id:int}", async (int id, ReportStore store, CancellationToken ct) => await store.GetAsync(id, ct));
        return app;
    }
}
