using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Application;

/// <summary>Subscriber for simulation events (persistence, recovery tracking, ...). Invoked outside the engine lock.</summary>
public interface IMachineEventHandler
{
    Task HandleAsync(MachineEvent machineEvent, MachineSnapshot snapshot, CancellationToken ct);
}

/// <summary>Receives every published snapshot (about 10 Hz while running).</summary>
public interface IMachineSnapshotObserver
{
    Task ObserveAsync(MachineSnapshot snapshot, CancellationToken ct);
}

/// <summary>Pushes real-time updates to connected operator clients.</summary>
public interface IRealtimeNotifier
{
    Task SendAsync(string eventName, object payload, CancellationToken ct = default);
}

/// <summary>Identifies the persisted session / fault the machine is currently in, for traceability links.</summary>
public interface IMachineContext
{
    int? SessionId { get; }

    int? OpenFaultEventId { get; }
}
