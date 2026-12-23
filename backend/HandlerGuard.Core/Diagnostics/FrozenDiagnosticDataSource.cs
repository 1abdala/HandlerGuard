using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Diagnostics;

/// <summary>
/// Copy of the observable data at one moment. A language model takes seconds to minutes; working on a copy keeps its
/// evidence consistent even if the machine is recovered or reset meanwhile.
/// </summary>
public sealed class FrozenDiagnosticDataSource : IDiagnosticDataSource
{
    private readonly DiagnosticState _state;
    private readonly IReadOnlyList<TelemetrySample> _telemetry;
    private readonly IReadOnlyList<AlarmInfo> _alarms;
    private readonly IReadOnlyList<MachineEvent> _events;
    private readonly IReadOnlyList<FaultHistoryEntry> _prior;

    public FrozenDiagnosticDataSource(IDiagnosticDataSource live)
    {
        Options = live.Options;
        _state = live.GetState();
        _telemetry = [.. live.GetTelemetry()];
        _alarms = [.. live.GetAlarms()];
        _events = [.. live.GetEvents()];
        _prior = [.. live.GetPriorFaults(50)];
    }

    public SimulationOptions Options { get; }

    public DiagnosticState GetState() => _state;

    public IReadOnlyList<TelemetrySample> GetTelemetry() => _telemetry;

    public IReadOnlyList<AlarmInfo> GetAlarms() => _alarms;

    public IReadOnlyList<MachineEvent> GetEvents() => _events;

    public IReadOnlyList<FaultHistoryEntry> GetPriorFaults(int limit) => [.. _prior.Take(limit)];
}
