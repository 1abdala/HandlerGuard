using System.Collections.Concurrent;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Recovery;
using HandlerGuard.Core.Simulation;
using Microsoft.Extensions.Options;

namespace HandlerGuard.Api.Services;

/// <summary>
/// Thread-safe owner of the single <see cref="SimulationEngine"/>. All access goes through one lock because the
/// engine is not thread-safe; engine events are queued and dispatched later, outside the lock.
/// </summary>
public sealed class SimulationHost : IMachineController, IEngineAccessor, IEventPipeline
{
    private readonly object _gate = new();
    private readonly SimulationEngine _engine;
    private readonly ConcurrentQueue<MachineEvent> _events = new();
    private long _version;
    // Events raised by the engine and not yet fully handled. Counted when the event is RAISED (under the engine lock), so
    // there is no instant at which an event exists but nothing says so: not between "raised" and "queued", not between
    // "drained" and "handled".
    private readonly object _pendingGate = new();
    private int _pending;
    private TaskCompletionSource _idle = CompletedSignal();

    public SimulationHost(IOptions<SimulationOptions> options, TimeProvider time)
    {
        _engine = new SimulationEngine(options.Value, () => time.GetUtcNow());
        _engine.EventRaised += OnEngineEvent;
    }

    public long Version => Interlocked.Read(ref _version);

    public SimulationEngine UnsafeEngine => _engine;

    /// <summary>Runs <paramref name="action"/> against the engine while holding the lock.</summary>
    public T Read<T>(Func<SimulationEngine, T> action)
    {
        lock (_gate)
        {
            return action(_engine);
        }
    }

    /// <summary>Advances the simulation by <paramref name="wallElapsed"/> of real time scaled by the speed multiplier.</summary>
    public int Advance(TimeSpan wallElapsed)
    {
        lock (_gate)
        {
            var ticks = _engine.Advance(wallElapsed * _engine.SpeedMultiplier);
            if (ticks > 0)
            {
                Interlocked.Increment(ref _version);
            }

            return ticks;
        }
    }

    /// <summary>Drains engine events produced since the last call (called by the background service).</summary>
    public IReadOnlyList<MachineEvent> DrainEvents()
    {
        var list = new List<MachineEvent>();
        while (_events.TryDequeue(out var e))
        {
            list.Add(e);
        }

        return list;
    }

    /// <summary>Called by the background service once every handler has finished with <paramref name="count"/> drained events.</summary>
    public void EndHandling(int count)
    {
        lock (_pendingGate)
        {
            _pending -= count;
            if (_pending <= 0)
            {
                _pending = 0;
                _idle.TrySetResult();
            }
        }
    }

    public async Task<bool> WaitUntilHandledAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        Task idle;
        lock (_pendingGate)
        {
            idle = _idle.Task;
        }

        try
        {
            await idle.WaitAsync(timeout, ct).ConfigureAwait(false);
            return true;
        }
        catch (TimeoutException)
        {
            return false;
        }
    }

    private void OnEngineEvent(MachineEvent e)
    {
        lock (_pendingGate)
        {
            if (_pending == 0)
            {
                _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            _pending++;
        }

        _events.Enqueue(e);
    }

    private static TaskCompletionSource CompletedSignal()
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        tcs.SetResult();
        return tcs;
    }

    public MachineSnapshot GetSnapshot() => Read(e => e.GetSnapshot());

    /// <summary>Snapshot that also carries the motion of every tick after <paramref name="motionAfter"/>.</summary>
    public MachineSnapshot GetSnapshot(long motionAfter) => Read(e => e.GetSnapshot(motionAfter));

    public void Start() => Command(e => e.Start());

    public void Pause() => Command(e => e.Pause());

    public void Resume() => Command(e => e.Resume());

    public void Reset() => Command(e => e.Reset());

    public void RequestIdle() => Command(e => e.RequestIdle());

    public void SetSpeed(double multiplier) => Command(e => e.SetSpeed(multiplier));

    public void InjectFault(FaultType type, bool recoveryFailsOnce) => Command(e => e.InjectFault(type, recoveryFailsOnce));

    public void ClearInjectedFault() => Command(e => e.ClearInjectedFault());

    public void BeginRecovery(RecoveryAuthorization authorization) => Command(e => e.BeginRecovery(authorization));

    public IReadOnlyList<TelemetrySample> GetRecentTelemetry(double seconds, int stride) =>
        Read(e =>
        {
            var from = e.SimTime - seconds;
            var samples = e.RecentTelemetry.Where(s => s.SimTime >= from).ToList();
            return stride <= 1 ? samples : samples.Where((_, i) => i % stride == 0).ToList();
        });

    public IReadOnlyList<AlarmInfo> GetAlarms(bool activeOnly) =>
        Read(e => (activeOnly ? e.ActiveAlarms : e.Alarms).ToList());

    public IReadOnlyList<MachineEvent> GetEvents(int limit) =>
        Read(e => e.Events.TakeLast(Math.Clamp(limit, 1, 1000)).ToList());

    private void Command(Action<SimulationEngine> action)
    {
        lock (_gate)
        {
            action(_engine);
            Interlocked.Increment(ref _version);
        }
    }
}
