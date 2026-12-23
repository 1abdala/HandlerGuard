using HandlerGuard.Core.Application;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Infrastructure.Agent;
using HandlerGuard.Infrastructure.Email;
using HandlerGuard.Infrastructure.Monitoring;
using HandlerGuard.Infrastructure.Persistence;
using HandlerGuard.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionName = "HandlerGuard";

    public static IServiceCollection AddHandlerGuardInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // Read configuration lazily (at resolve time) so WebApplicationFactory/test overrides that are
        // applied after builder construction are honoured instead of silently using the default file.
        services.AddDbContextFactory<HandlerGuardDbContext>((sp, o) =>
        {
            var cs = sp.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionName) ?? "Data Source=data/handlerguard.db";
            EnsureDirectory(cs);
            o.UseSqlite(cs);
        });
        services.AddSingleton<DatabaseInitializer>();
        services.AddSingleton(TimeProvider.System);

        services.AddOptions<LlmOptions>().Configure<IConfiguration>((o, config) => config.GetSection("Llm").Bind(o));
        services.AddHttpClient(nameof(SemanticKernelNarrator));

        services.AddSingleton<IAuditLog, AuditLog>();
        services.AddSingleton<SessionRecorder>();
        services.AddSingleton<IMachineContext>(sp => sp.GetRequiredService<SessionRecorder>());
        services.AddSingleton<IMachineEventHandler>(sp => sp.GetRequiredService<SessionRecorder>());
        services.AddSingleton<IMachineSnapshotObserver>(sp => sp.GetRequiredService<SessionRecorder>());
        services.AddHostedService(sp => sp.GetRequiredService<SessionRecorder>());

        services.AddSingleton<RecoveryService>();
        services.AddSingleton<IRecoveryProposer>(sp => sp.GetRequiredService<RecoveryService>());
        services.AddSingleton<IMachineEventHandler>(sp => sp.GetRequiredService<RecoveryService>());

        services.AddSingleton<ReportStore>();
        services.AddSingleton<HistoryService>();
        services.AddSingleton<IPriorFaultStore, PriorFaultStore>();

        services.AddSingleton<ILlmNarrator>(sp =>
        {
            var options = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<LlmOptions>>();
            return options.Value.IsConfigured
                ? ActivatorUtilities.CreateInstance<SemanticKernelNarrator>(sp)
                : new NullNarrator();
        });
        services.AddSingleton<DiagnosticAgent>();
        services.AddSingleton<InvestigationService>();

        services.AddOptions<MonitorOptions>().Configure<IConfiguration>((o, config) => config.GetSection("Monitor").Bind(o));
        services.AddOptions<EmailOptions>().Configure(EmailOptions.BindFromEnvironment);
        services.AddHttpClient(nameof(ModelDiagnoser));
        services.AddSingleton<IModelDiagnoser, ModelDiagnoser>();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<BackendErrorLog>();
        services.AddSingleton<ILoggerProvider>(sp => sp.GetRequiredService<BackendErrorLog>());
        services.AddSingleton<IncidentStore>();

        // Registered after the recorder and the recovery service, so both have handled an event before the monitor reacts to it.
        services.AddSingleton<IncidentMonitor>();
        services.AddSingleton<IMachineEventHandler>(sp => sp.GetRequiredService<IncidentMonitor>());
        services.AddSingleton<IMachineSnapshotObserver>(sp => sp.GetRequiredService<IncidentMonitor>());
        services.AddHostedService(sp => sp.GetRequiredService<IncidentMonitor>());
        return services;
    }

    /// <summary>SQLite will not create missing parent directories, so do it for file databases.</summary>
    private static void EnsureDirectory(string connectionString)
    {
        var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString);
        var path = builder.DataSource;
        if (string.IsNullOrWhiteSpace(path) || path == ":memory:" || path.StartsWith("file:", StringComparison.Ordinal))
        {
            return;
        }

        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
    }
}
