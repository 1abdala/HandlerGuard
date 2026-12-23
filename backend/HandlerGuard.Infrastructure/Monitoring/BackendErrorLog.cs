using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace HandlerGuard.Infrastructure.Monitoring;

public sealed record BackendError(string Source, string ErrorType);

/// <summary>
/// Notices error-level log entries. Only the logger name and exception type are kept: messages can contain request data,
/// and nothing from them may reach the model or an email.
/// </summary>
[ProviderAlias("IncidentMonitor")]
public sealed class BackendErrorLog : ILoggerProvider
{
    private const int MaxQueued = 200;

    private readonly ConcurrentQueue<BackendError> _errors = new();

    public ILogger CreateLogger(string categoryName) =>
        categoryName.StartsWith("HandlerGuard.Infrastructure.Monitoring", StringComparison.Ordinal) || categoryName.StartsWith("HandlerGuard.Infrastructure.Email", StringComparison.Ordinal)
            ? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance // the monitor must not report on itself
            : new Watcher(this, categoryName[(categoryName.LastIndexOf('.') + 1)..]);

    public IReadOnlyList<BackendError> Drain()
    {
        var list = new List<BackendError>();
        while (_errors.TryDequeue(out var e))
        {
            list.Add(e);
        }

        return list;
    }

    public void Dispose()
    {
        // Nothing to release: the queue is plain memory.
    }

    private sealed class Watcher(BackendErrorLog owner, string source) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel is LogLevel.Error or LogLevel.Critical;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel) && owner._errors.Count < MaxQueued)
            {
                owner._errors.Enqueue(new BackendError(source, exception?.GetType().Name ?? "Error"));
            }
        }
    }
}
