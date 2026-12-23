using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;

namespace HandlerGuard.Tests.Integration;

/// <summary>Boots the real API against an isolated temporary SQLite file.</summary>
public sealed class HandlerGuardFactory : WebApplicationFactory<Program>
{
    public HandlerGuardFactory()
        : this(null)
    {
    }

    /// <summary>Not public: xUnit class fixtures require exactly one public constructor.</summary>
    internal HandlerGuardFactory(string? databasePath)
    {
        DatabasePath = databasePath ?? Path.Combine(Path.GetTempPath(), $"hg-test-{Guid.NewGuid():N}.db");
    }

    public string DatabasePath { get; }

    public Dictionary<string, string?> ExtraSettings { get; } = new();

    /// <summary>Keep the SQLite file on dispose (used by restart/persistence tests).</summary>
    public bool KeepDatabase { get; set; }

    /// <summary>Lets a test replace services (e.g. a proposer that fails) before the host is built.</summary>
    public Action<Microsoft.Extensions.DependencyInjection.IServiceCollection>? ConfigureServices { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        if (ConfigureServices is not null)
        {
            builder.ConfigureTestServices(ConfigureServices);
        }

        builder.ConfigureAppConfiguration((_, config) =>
        {
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:HandlerGuard"] = $"Data Source={DatabasePath}",
                ["Frontend:DistPath"] = "does-not-exist",
                ["Llm:Endpoint"] = string.Empty,
                ["Monitor:Enabled"] = "false", // tests that want the automatic agent turn it on
            };
            foreach (var kv in ExtraSettings)
            {
                settings[kv.Key] = kv.Value;
            }

            config.AddInMemoryCollection(settings);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && !KeepDatabase)
        {
            // Only THIS database's pool: ClearAllPools() would also tear down the connections of every other test host that is
            // running in parallel (and may be in the middle of its own shutdown).
            using (var own = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={DatabasePath}"))
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearPool(own);
            }
            foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
            {
                try
                {
                    File.Delete(DatabasePath + suffix);
                }
                catch (IOException)
                {
                    // Best effort cleanup of temp files.
                }
            }
        }
    }
}
