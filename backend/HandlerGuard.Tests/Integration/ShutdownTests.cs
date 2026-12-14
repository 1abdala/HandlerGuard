using HandlerGuard.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using static HandlerGuard.Tests.Integration.WorkflowTestKit;

namespace HandlerGuard.Tests.Integration;

public class ShutdownTests
{
    /// <summary>
    /// Regression: closing a session was "check that one is open" followed by "read its id" as two separate steps, so two
    /// closers (shutdown racing a reset or another shutdown path) made the second one throw "Nullable object must have a
    /// value" out of the host's stop sequence.
    /// </summary>
    [Fact]
    public async Task Concurrent_stops_close_the_open_session_exactly_once_and_never_throw()
    {
        using var factory = new HandlerGuardFactory();
        var api = new ApiTestClient(factory.CreateClient());
        await StartFast(api);
        var recorder = factory.Services.GetRequiredService<SessionRecorder>();
        Assert.NotNull(recorder.SessionId);

        var stops = Enumerable.Range(0, 8).Select(_ => Task.Run(() => recorder.StopAsync(CancellationToken.None))).ToArray();
        await Task.WhenAll(stops); // would throw InvalidOperationException before the fix

        Assert.Null(recorder.SessionId);
        var audit = await api.GetAsync("/api/history/audit?sessionId=1&limit=500");
        Assert.Equal(1, audit.EnumerateArray().Count(e => e.GetProperty("action").GetString() == "SessionEnded"));
        var session = await api.GetAsync("/api/history/sessions/1");
        Assert.Equal("shutdown", session.GetProperty("session").GetProperty("endReason").GetString());
    }
}
