using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Infrastructure.Agent;
using HandlerGuard.Infrastructure.Email;
using HandlerGuard.Tests.Integration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using static HandlerGuard.Tests.Integration.WorkflowTestKit;

namespace HandlerGuard.Tests.Monitoring;

/// <summary>The real application with the monitor on, a fake model and a fake mail server.</summary>
internal static class IncidentTestKit
{
    public const string Password = "s3cret-app-password";

    internal sealed class LogCapture : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Enqueue(formatter(state, exception) + exception);

        public void Dispose()
        {
        }
    }

    internal sealed class App : IDisposable
    {
        public App(string? modelEndpoint, FakeSmtpServer? smtp, int modelTimeout = 30, Action<IServiceCollection>? services = null)
        {
            Factory = new HandlerGuardFactory
            {
                ConfigureServices = s =>
                {
                    // Always replaced: real HANDLERGUARD_Email__* variables on a developer's computer must never be used by a test.
                    s.AddSingleton(Options.Create(new EmailOptions
                    {
                        Host = smtp is null ? null : "127.0.0.1",
                        Port = smtp?.Port ?? 0,
                        Security = EmailSecurity.None,
                        Username = "user@example.test",
                        Password = Password,
                        From = "handlerguard@example.test",
                        To = "owner@example.test",
                        TimeoutSeconds = 5,
                    }));
                    s.AddSingleton<ILoggerProvider>(Log);
                    services?.Invoke(s);
                },
            };
            Factory.ExtraSettings["Monitor:Enabled"] = "true";
            Factory.ExtraSettings["Monitor:ModelTimeoutSeconds"] = modelTimeout.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Factory.ExtraSettings["Llm:Endpoint"] = modelEndpoint ?? string.Empty;
            Factory.ExtraSettings["Llm:Model"] = "fake:1";
            Factory.ExtraSettings["Llm:ApiKey"] = "sk-test-key";
            Api = new ApiTestClient(Factory.CreateClient());
        }

        public LogCapture Log { get; } = new();

        public HandlerGuardFactory Factory { get; }

        public ApiTestClient Api { get; }

        public void Dispose() => Factory.Dispose();

        public async Task<JsonElement> FaultAsync(string type)
        {
            await StartFast(Api);
            await FaultMachine(Api, type);
            return await SettledAsync();
        }

        /// <summary>The newest incident once rules, model and emails are all finished.</summary>
        public Task<JsonElement> SettledAsync() => WaitAsync(i =>
            i.GetProperty("severity").GetString() == "Fault"
            && i.GetProperty("proposalId").ValueKind == JsonValueKind.Number
            && i.GetProperty("comparison").GetString() != "Pending"
            && Status(i, "email") is not "Pending" && Status(i, "followUp") is not "Pending"
            && Status(i, "disagreement") is not "Pending");

        public async Task<JsonElement> WaitAsync(Func<JsonElement, bool> done, int seconds = 45)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            var last = default(JsonElement);
            while (DateTime.UtcNow < deadline)
            {
                var list = (await Api.GetAsync("/api/incidents")).EnumerateArray().ToList();
                if (list.Count > 0 && done(last = list[0]))
                {
                    // One follow-up step may be about to start; it must be stable, not just momentarily quiet.
                    await Task.Delay(400);
                    var again = await Api.GetAsync($"/api/incidents/{last.GetProperty("id").GetInt32()}");
                    if (done(again))
                    {
                        return again;
                    }
                }

                await Task.Delay(50);
            }

            throw new Xunit.Sdk.XunitException($"{string.Join('\n', Log.Lines.Where(l => l.Contains("diagnosis failed", StringComparison.Ordinal)))}\nIncident did not reach the expected state. Last: {last}");
        }
    }

    public static string? Status(JsonElement incident, string mail) => incident.GetProperty(mail).GetProperty("status").GetString();

    public static async Task AssertNothingExecuted(ApiTestClient api)
    {
        Assert.Equal("Faulted", await api.StateAsync());
        var p = Assert.Single((await api.GetAsync("/api/recovery/proposals")).EnumerateArray());
        Assert.Equal("Pending", p.GetProperty("status").GetString());
        Assert.Equal(0, p.GetProperty("executions").GetArrayLength());
    }
}
