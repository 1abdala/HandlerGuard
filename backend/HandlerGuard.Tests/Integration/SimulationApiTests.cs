using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace HandlerGuard.Tests.Integration;

public class SimulationApiTests : IDisposable
{
    private readonly HandlerGuardFactory _factory = new();
    private readonly ApiTestClient _api;

    public SimulationApiTests()
    {
        _api = new ApiTestClient(_factory.CreateClient());
    }

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Machine_starts_stopped_and_idle()
    {
        var snap = await _api.Snapshot();

        Assert.Equal("Stopped", snap.GetProperty("mode").GetString());
        Assert.Equal("Idle", snap.GetProperty("state").GetString());
        Assert.Equal(9, snap.GetProperty("components").GetArrayLength());
    }

    [Fact]
    public async Task Start_runs_the_machine_through_real_time_and_pause_freezes_it()
    {
        await _api.PostAsync("/api/simulation/speed", new { multiplier = 8 });
        await _api.PostAsync("/api/simulation/start");

        var snap = await _api.WaitForAsync(s => s.GetProperty("counters").GetProperty("processed").GetInt32() >= 1, TimeSpan.FromSeconds(15), "first device processed");
        Assert.Equal("Running", snap.GetProperty("mode").GetString());

        await _api.PostAsync("/api/simulation/pause");
        var frozen = (await _api.Snapshot()).GetProperty("simTime").GetDouble();
        await Task.Delay(400);
        Assert.Equal(frozen, (await _api.Snapshot()).GetProperty("simTime").GetDouble());

        await _api.PostAsync("/api/simulation/resume");
        await _api.WaitForAsync(s => s.GetProperty("simTime").GetDouble() > frozen + 1, TimeSpan.FromSeconds(5), "time to advance after resume");
    }

    [Fact]
    public async Task Injected_vacuum_leak_faults_the_machine_and_highlights_the_pick_arm()
    {
        await _api.PostAsync("/api/simulation/speed", new { multiplier = 8 });
        await _api.PostAsync("/api/simulation/start");
        await _api.WaitForAsync(s => s.GetProperty("simTime").GetDouble() > 15, TimeSpan.FromSeconds(10), "warm-up");

        var injected = await _api.PostAsync("/api/faults/inject", new { type = "VacuumLeak" });
        Assert.Equal("VacuumLeak", injected.GetProperty("injectedFault").GetProperty("type").GetString());

        var faulted = await _api.WaitForAsync(s => s.GetProperty("state").GetString() == "Faulted", TimeSpan.FromSeconds(20), "machine to fault");
        var pickArm = faulted.GetProperty("components").EnumerateArray().Single(c => c.GetProperty("id").GetString() == "PickArm");
        Assert.Equal("Fault", pickArm.GetProperty("status").GetString());

        var alarms = await _api.GetAsync("/api/alarms?active=true");
        Assert.Contains(alarms.EnumerateArray(), a => a.GetProperty("severity").GetString() == "Fault");

        var cleared = await _api.PostAsync("/api/faults/clear", expected: HttpStatusCode.Conflict);
        Assert.Equal("recovery_required", cleared.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Invalid_commands_return_problem_details_with_stable_codes()
    {
        var notStarted = await _api.PostAsync("/api/faults/inject", new { type = "AxisDrift" }, HttpStatusCode.Conflict);
        Assert.Equal("not_started", notStarted.GetProperty("code").GetString());

        var unknown = await _api.PostAsync("/api/faults/inject", new { type = "Meteor" }, HttpStatusCode.BadRequest);
        Assert.Equal("unknown_fault", unknown.GetProperty("code").GetString());

        var pause = await _api.PostAsync("/api/simulation/pause", expected: HttpStatusCode.Conflict);
        Assert.Equal("not_running", pause.GetProperty("code").GetString());

        var speed = await _api.PostAsync("/api/simulation/speed", new { multiplier = 50 }, HttpStatusCode.BadRequest);
        Assert.Equal("invalid_speed", speed.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Telemetry_endpoint_returns_samples_generated_by_the_simulator()
    {
        await _api.PostAsync("/api/simulation/speed", new { multiplier = 8 });
        await _api.PostAsync("/api/simulation/start");
        await _api.WaitForAsync(s => s.GetProperty("simTime").GetDouble() > 12, TimeSpan.FromSeconds(10), "some simulated time");

        var samples = await _api.GetAsync("/api/telemetry/recent?seconds=60&stride=2");

        Assert.True(samples.GetArrayLength() > 20);
        var last = samples.EnumerateArray().Last();
        Assert.True(last.TryGetProperty("vacuumKpa", out _));
        Assert.True(last.GetProperty("simTime").GetDouble() > 11);
    }

    [Fact]
    public async Task Fault_catalog_lists_the_three_scenarios()
    {
        var catalog = await _api.GetAsync("/api/faults/catalog");

        Assert.Equal(["VacuumLeak", "AxisDrift", "VisionTimeout"], catalog.EnumerateArray().Select(f => f.GetProperty("type").GetString()!));
    }

    [Fact]
    public async Task SignalR_streams_live_snapshots_that_match_the_rest_state()
    {
        var server = _factory.Server;
        var connection = new HubConnectionBuilder()
            .WithUrl(new Uri(server.BaseAddress, "hubs/machine"), o => o.HttpMessageHandlerFactory = _ => server.CreateHandler())
            .Build();
        var snapshots = new List<JsonElement>();
        connection.On<JsonElement>("snapshot", e =>
        {
            lock (snapshots)
            {
                snapshots.Add(e);
            }
        });
        await connection.StartAsync();

        await _api.PostAsync("/api/simulation/speed", new { multiplier = 4 });
        await _api.PostAsync("/api/simulation/start");
        await Task.Delay(1500);
        await connection.DisposeAsync();

        List<JsonElement> copy;
        lock (snapshots)
        {
            copy = [.. snapshots];
        }

        Assert.True(copy.Count >= 8, $"expected a stream of snapshots, got {copy.Count}");
        var times = copy.Select(s => s.GetProperty("simTime").GetDouble()).ToList();
        Assert.Equal(times.OrderBy(t => t), times);
        Assert.True(times[^1] > times[0]);
        Assert.Contains(copy, s => s.GetProperty("mode").GetString() == "Running");
        Assert.Contains(copy, s => s.GetProperty("state").GetString() is "Loading" or "Picking" or "Moving");
    }
}
