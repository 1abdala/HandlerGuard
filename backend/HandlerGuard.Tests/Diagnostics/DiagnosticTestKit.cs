using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Diagnostics;

internal sealed class EngineAccessor : IEngineAccessor
{
    public EngineAccessor(SimulationEngine engine)
    {
        Engine = engine;
    }

    public SimulationEngine Engine { get; }

    public T Read<T>(Func<SimulationEngine, T> action) => action(Engine);
}

internal static class DiagnosticTestKit
{
    public static (SimulationEngine Engine, EngineDiagnosticDataSource Data) NewMachine(ulong seed, double warmupSeconds = 30)
    {
        var engine = NewEngine(seed);
        Run(engine, warmupSeconds);
        return (engine, new EngineDiagnosticDataSource(new EngineAccessor(engine)));
    }

    public static DiagnosticToolbox Toolbox(EngineDiagnosticDataSource data, IRecoveryProposer? proposer = null) => new(data, proposer, new FixedTime());

    public static DiagnosticReport Diagnose(EngineDiagnosticDataSource data) => Toolbox(data).GenerateDiagnosticReport();

    /// <summary>Injects a fault and runs until the machine faults, returning the elapsed simulated time.</summary>
    public static SimulationEngine Faulted(ulong seed, FaultType type)
    {
        var (engine, _) = NewMachine(seed);
        engine.InjectFault(type);
        RunUntil(engine, e => e.State == MachineState.Faulted, 90, $"{type} to fault");
        return engine;
    }

    public sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Epoch;
    }
}
