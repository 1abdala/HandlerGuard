using System.Text.Json;
using static HandlerGuard.Tests.Integration.WorkflowTestKit;

namespace HandlerGuard.Tests.Integration;

/// <summary>
/// Every place the app shows "when did this happen" must be a real (server wall-clock) time and must agree with the others.
/// Simulated elapsed time (SimTime) is a different quantity: above 1x speed it runs ahead of the wall clock, and when it was
/// used to build timestamps the Alarms tab said an alarm was raised minutes after the audit trail recorded the fault.
/// </summary>
public class TimestampConsistencyTests : IDisposable
{
    private readonly HandlerGuardFactory _factory = new();
    private readonly ApiTestClient _api;

    public TimestampConsistencyTests() => _api = new ApiTestClient(_factory.CreateClient());

    public void Dispose() => _factory.Dispose();

    private static DateTimeOffset T(JsonElement e, string name) => e.GetProperty(name).GetDateTimeOffset();

    private static void Near(DateTimeOffset expected, DateTimeOffset actual, double seconds, string what) =>
        Assert.True(Math.Abs((expected - actual).TotalSeconds) <= seconds, $"{what}: {expected:HH:mm:ss.fff} vs {actual:HH:mm:ss.fff} differ by {(expected - actual).TotalSeconds:0.0}s (allowed {seconds}s)");

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(8)]
    public async Task Alarms_events_history_and_audit_agree_with_the_wall_clock_at_every_speed(double speed)
    {
        var wallStart = DateTimeOffset.UtcNow;
        await _api.PostAsync("/api/simulation/speed", new { multiplier = speed });
        await _api.PostAsync("/api/simulation/start");
        await _api.WaitForAsync(s => s.GetProperty("simTime").GetDouble() > 12, TimeSpan.FromSeconds(40), "warm-up");

        var beforeInject = DateTimeOffset.UtcNow;
        await _api.PostAsync("/api/faults/inject", new { type = "VacuumLeak" });
        var faulted = await _api.WaitForAsync(s => s.GetProperty("state").GetString() == "Faulted", TimeSpan.FromSeconds(180), "fault");
        var afterFault = DateTimeOffset.UtcNow;

        var alarm = faulted.GetProperty("activeAlarms").EnumerateArray().First(a => a.GetProperty("severity").GetString() == "Fault");
        var raised = T(alarm, "raisedAt");
        var raisedSim = alarm.GetProperty("raisedAtSimTime").GetDouble();

        // 1. The alarm's time is a time on the real clock, between "I injected the fault" and "I saw the machine fault".
        Assert.InRange(raised, beforeInject - TimeSpan.FromSeconds(1), afterFault + TimeSpan.FromSeconds(1));

        // 2. Simulated time is kept, separately, and is NOT a clock time: it runs faster than the wall above 1x.
        var wallElapsed = (raised - wallStart).TotalSeconds;
        if (speed > 1)
        {
            Assert.True(raisedSim > wallElapsed * 1.5, $"sim {raisedSim:0}s should be well ahead of wall {wallElapsed:0}s at {speed}x");
        }
        else
        {
            Assert.InRange(raisedSim, wallElapsed - 8, wallElapsed + 1);
        }

        // 3. The machine-event stream agrees with the alarm.
        var events = await _api.GetAsync("/api/events?limit=200");
        var machineFaulted = events.EnumerateArray().Single(e => e.GetProperty("type").GetString() == "MachineFaulted");
        Near(raised, T(machineFaulted, "timestamp"), 1.5, "alarm vs MachineFaulted event");
        Assert.All(events.EnumerateArray(), e => Assert.InRange(T(e, "timestamp"), wallStart - TimeSpan.FromSeconds(1), afterFault + TimeSpan.FromSeconds(1)));

        // 4. The audit trail agrees (it is written a moment after the event, from the same wall clock).
        var audit = await WaitForAudit("MachineFaulted");
        Near(raised, T(audit, "timestamp"), 2.5, "alarm vs audit MachineFaulted");

        // 5. History agrees: the fault row and the stored alarm record.
        var session = await _api.GetAsync("/api/history/sessions/1");
        var fault = session.GetProperty("faults").EnumerateArray().Single();
        Near(raised, T(fault, "faultedAt"), 2.5, "alarm vs history faultedAt");
        Near(beforeInject, T(fault, "injectedAt"), 2.5, "history injectedAt vs request time");
        var stored = session.GetProperty("alarms").EnumerateArray().First(a => a.GetProperty("code").GetString() == alarm.GetProperty("code").GetString());
        Near(raised, T(stored, "raisedAt"), 0.5, "live alarm vs stored alarm record");
    }

    private async Task<JsonElement> WaitForAudit(string action)
    {
        for (var i = 0; i < 100; i++)
        {
            var found = (await _api.GetAsync("/api/history/audit?limit=300")).EnumerateArray().FirstOrDefault(e => e.GetProperty("action").GetString() == action);
            if (found.ValueKind == JsonValueKind.Object)
            {
                return found;
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException($"audit entry {action} never appeared");
    }
}
