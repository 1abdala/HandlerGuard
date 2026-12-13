using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Diagnostics;

/// <summary>Serialised access to the simulation engine (implemented by <c>SimulationHost</c>; trivial in tests).</summary>
public interface IEngineAccessor
{
    T Read<T>(Func<SimulationEngine, T> action);
}

/// <summary>Fault history from previous sessions (observable facts only; never the injected scenario).</summary>
public interface IPriorFaultStore
{
    IReadOnlyList<FaultHistoryEntry> GetRecent(int limit);
}

public sealed class NullPriorFaultStore : IPriorFaultStore
{
    public IReadOnlyList<FaultHistoryEntry> GetRecent(int limit) => [];
}

/// <summary>
/// Read-only projection of the engine for the diagnostic tools. It deliberately hides the test bench ground
/// truth (the injected fault and fault-injection events) so the agent has to diagnose from observable data.
/// </summary>
public sealed class EngineDiagnosticDataSource : IDiagnosticDataSource
{
    private readonly IEngineAccessor _engine;
    private readonly IPriorFaultStore _prior;

    public EngineDiagnosticDataSource(IEngineAccessor engine, IPriorFaultStore? prior = null)
    {
        _engine = engine;
        _prior = prior ?? new NullPriorFaultStore();
    }

    public SimulationOptions Options => _engine.Read(e => e.Options);

    public DiagnosticState GetState() =>
        _engine.Read(e =>
        {
            var s = e.GetSnapshot();
            return new DiagnosticState(s.State, s.Mode, s.Step, s.StepId, s.SimTime, s.Timestamp, s.SessionNumber, s.Components, s.ActiveAlarms, s.Counters, s.Recovery, s.Devices, s.Telemetry);
        });

    public IReadOnlyList<TelemetrySample> GetTelemetry() => _engine.Read(e => e.RecentTelemetry.ToList());

    public IReadOnlyList<AlarmInfo> GetAlarms() => _engine.Read(e => e.Alarms.ToList());

    public IReadOnlyList<MachineEvent> GetEvents() =>
        _engine.Read(e => e.Events.Where(ev => ev.Type is not (EventType.FaultInjected or EventType.FaultCleared)).ToList());

    public IReadOnlyList<FaultHistoryEntry> GetPriorFaults(int limit) => _prior.GetRecent(limit);
}
