using HandlerGuard.Api.Endpoints;
using HandlerGuard.Api.Hubs;
using HandlerGuard.Api.Infrastructure;
using HandlerGuard.Api.Services;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Infrastructure;
using HandlerGuard.Infrastructure.Persistence;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.FileProviders;
using System.Text.Json.Serialization;

if (args.Contains(EmailTestCommand.Argument))
{
    return await EmailTestCommand.RunAsync();
}

var builder = WebApplication.CreateBuilder(args);

// Every request body in this API is a few hundred bytes of JSON; refuse anything bigger instead of buffering 30 MB.
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = WebSecurity.MaxBodyBytes);

// Environment variables such as HANDLERGUARD_Llm__Endpoint override appsettings.json (see .env.example).
builder.Configuration.AddEnvironmentVariables(prefix: "HANDLERGUARD_");

builder.Services.AddHandlerGuardInfrastructure(builder.Configuration);
builder.Services.Configure<SimulationOptions>(builder.Configuration.GetSection("Simulation"));
builder.Services.AddSingleton<SimulationHost>();
builder.Services.AddSingleton<IMachineController>(sp => sp.GetRequiredService<SimulationHost>());
builder.Services.AddSingleton<IEngineAccessor>(sp => sp.GetRequiredService<SimulationHost>());
builder.Services.AddSingleton<IEventPipeline>(sp => sp.GetRequiredService<SimulationHost>());
builder.Services.AddSingleton<IDiagnosticDataSource>(sp => new EngineDiagnosticDataSource(sp.GetRequiredService<IEngineAccessor>(), sp.GetRequiredService<IPriorFaultStore>()));
builder.Services.AddSingleton<IRealtimeNotifier, SignalRNotifier>();
builder.Services.AddHostedService<SimulationBackgroundService>();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

builder.Services.Configure<JsonOptions>(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSignalR().AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// Each investigation persists a full report with its tool timeline; cap how fast they can be started.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddFixedWindowLimiter(DiagnosticsEndpoints.RateLimitPolicy, w =>
    {
        w.PermitLimit = 30;
        w.Window = TimeSpan.FromMinutes(1);
        w.QueueLimit = 0;
    });
});

builder.Services.AddCors();
builder.Services.AddOptions<CorsOptions>().Configure<IConfiguration>((o, config) =>
{
    var origins = config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
    o.AddDefaultPolicy(p => p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials());
});

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages(); // empty 4xx/5xx responses (bad JSON, 404, 415) become RFC 7807 problem details
app.UseWebSecurity();
app.UseCors();
app.UseRateLimiter();

// Serve the built frontend from the same origin when it exists (single-process demo mode).
var distPath = Path.GetFullPath(Path.Combine(app.Environment.ContentRootPath, app.Configuration["Frontend:DistPath"] ?? "frontend/dist"));
var serveFrontend = Directory.Exists(distPath) && File.Exists(Path.Combine(distPath, "index.html"));
if (serveFrontend)
{
    var files = new PhysicalFileProvider(distPath);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
}

app.MapHealthEndpoints();
app.MapSimulationEndpoints();
app.MapDiagnosticsEndpoints();
app.MapRecoveryEndpoints();
app.MapHistoryEndpoints();
app.MapIncidentEndpoints();
app.MapHub<MachineHub>(MachineHub.Path);

if (serveFrontend)
{
    // Client-side routes fall back to the SPA shell, but an unknown /api or /hubs path must stay a JSON 404. The "nonfile"
    // constraint is essential: without it the fallback also matches /assets/*.js, and the static-file middleware (which
    // yields to any matched endpoint) would never serve the real file.
    app.MapFallbackToFile("{*path:nonfile:regex(^(?!api/|api$|hubs/).*$)}", "index.html", new StaticFileOptions { FileProvider = new PhysicalFileProvider(distPath) });
}

await app.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync();
app.Logger.LogInformation("HandlerGuard API starting. Frontend served from backend: {Serve}", serveFrontend);

try
{
    await app.RunAsync();
}
catch (IOException ex) when (ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
                              || ex.InnerException is System.Net.Sockets.SocketException { SocketErrorCode: System.Net.Sockets.SocketError.AddressAlreadyInUse })
{
    // A second copy (or any other program) already owns the port. Say so plainly instead of dying with an unhandled
    // exception, a stack trace and a core dump (SIGABRT), which is what an unhandled bind failure produces.
    // Written to stderr directly: the failed start has already torn the host down, and on Windows that disposes the
    // event-log logging provider, so logging through the host would throw again.
    Console.Error.WriteLine("Cannot start: the port is already in use. Stop the other HandlerGuard instance or set HANDLERGUARD_Urls to a free port.");
    Environment.ExitCode = 98;
}

return Environment.ExitCode;

/// <summary>Marker so integration tests can use WebApplicationFactory&lt;Program&gt;.</summary>
public partial class Program;
