using System.Diagnostics;
using HandlerGuard.Api.Hubs;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Simulation;
using Microsoft.AspNetCore.SignalR;

namespace HandlerGuard.Api.Services;

/// <summary>
/// Real-time loop: advances the simulation by the measured wall-clock time (so a busy single-core host never
/// slows simulated time) and pushes snapshots/events to SignalR clients.
/// </summary>
public sealed class SimulationBackgroundService : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan MaxCatchUp = TimeSpan.FromMilliseconds(500);

    private readonly SimulationHost _host;
    private readonly IHubContext<MachineHub> _hub;
    private readonly IEnumerable<IMachineEventHandler> _handlers;
    private readonly IEnumerable<IMachineSnapshotObserver> _observers;
    private readonly ILogger<SimulationBackgroundService> _logger;
    private long _lastSentVersion = -1;
    private long _lastSentSequence;

    public SimulationBackgroundService(
        SimulationHost host,
        IHubContext<MachineHub> hub,
        IEnumerable<IMachineEventHandler> handlers,
        IEnumerable<IMachineSnapshotObserver> observers,
        ILogger<SimulationBackgroundService> logger)
    {
        _host = host;
        _hub = hub;
        _handlers = handlers;
        _observers = observers;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        var last = Stopwatch.GetTimestamp();
        try
        {
            await RunLoopAsync(timer, last, stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown: WaitForNextTickAsync throws instead of returning false when the token is cancelled, and an
            // escaping cancellation is reported by the host as an unhandled background-service failure.
        }
    }

    private async Task RunLoopAsync(PeriodicTimer timer, long last, CancellationToken stoppingToken)
    {
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            var now = Stopwatch.GetTimestamp();
            var elapsed = Stopwatch.GetElapsedTime(last, now);
            last = now;
            if (elapsed > MaxCatchUp)
            {
                elapsed = MaxCatchUp;
            }

            try
            {
                _host.Advance(elapsed);
                await PublishAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // The loop must survive any single failure (e.g. a client disconnecting mid-send).
                _logger.LogError(ex, "Simulation loop iteration failed");
            }
        }
    }

    private async Task PublishAsync(CancellationToken ct)
    {
        var events = _host.DrainEvents();
        try
        {
            await PublishCoreAsync(events, ct).ConfigureAwait(false);
        }
        finally
        {
            _host.EndHandling(events.Count);
        }
    }

    private async Task PublishCoreAsync(IReadOnlyList<MachineEvent> events, CancellationToken ct)
    {
        var version = _host.Version;
        if (events.Count == 0 && version == _lastSentVersion)
        {
            return;
        }

        // After a reset the sequence starts again below the last one sent; the snapshot then carries just the current position.
        var snapshot = _host.GetSnapshot(_lastSentSequence);
        _lastSentVersion = version;
        _lastSentSequence = snapshot.Sequence;
        await _hub.Clients.All.SendAsync(HubEvents.Snapshot, snapshot, ct).ConfigureAwait(false);
        foreach (var observer in _observers)
        {
            try
            {
                await observer.ObserveAsync(snapshot, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Snapshot observer {Observer} failed", observer.GetType().Name);
            }
        }

        var alarmsChanged = false;
        foreach (var e in events)
        {
            await _hub.Clients.All.SendAsync(HubEvents.MachineEvent, e, ct).ConfigureAwait(false);
            alarmsChanged |= e.Type is EventType.AlarmRaised or EventType.AlarmCleared;
            foreach (var handler in _handlers)
            {
                try
                {
                    await handler.HandleAsync(e, snapshot, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Event handler {Handler} failed for {Type}", handler.GetType().Name, e.Type);
                }
            }
        }

        if (alarmsChanged)
        {
            await _hub.Clients.All.SendAsync(HubEvents.AlarmsChanged, new { version }, ct).ConfigureAwait(false);
        }
    }
}
