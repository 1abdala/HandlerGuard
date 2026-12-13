using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace HandlerGuard.Tests.Integration;

public class StartupTests
{
    /// <summary>
    /// Regression for the "unexplained backend abort": starting a second copy while the port was taken threw an unhandled
    /// Kestrel bind exception and the process died with SIGABRT and a core dump (exit code 134). It must now fail cleanly.
    /// </summary>
    [Fact]
    public async Task Starting_on_a_port_that_is_taken_exits_with_a_clear_message_not_a_crash()
    {
        using var occupied = new TcpListener(IPAddress.Loopback, 0);
        occupied.Start();
        var port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        var dll = typeof(Program).Assembly.Location;
        var dotnet = Environment.ProcessPath!;
        var db = Path.Combine(Path.GetTempPath(), $"hg-startup-{Guid.NewGuid():N}.db");

        var psi = new ProcessStartInfo(dotnet, $"\"{dll}\"")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(dll)!,
        };
        psi.Environment["HANDLERGUARD_Urls"] = $"http://127.0.0.1:{port}";
        psi.Environment["HANDLERGUARD_ConnectionStrings__HandlerGuard"] = $"Data Source={db}";
        psi.Environment["DOTNET_ENVIRONMENT"] = "Production";
        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";

        using var process = Process.Start(psi)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await process.WaitForExitAsync(cts.Token);
        var text = await output + await error;

        Assert.True(process.ExitCode == 98, $"exit code {process.ExitCode}; dll={dll}; files={string.Join(',', Directory.GetFiles(Path.GetDirectoryName(dll)!, "HandlerGuard.Api*").Select(Path.GetFileName))}; output:\n{text}");
        Assert.Contains("already in use", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Unhandled exception", text, StringComparison.OrdinalIgnoreCase);
        try { File.Delete(db); } catch (IOException) { }
    }
}
