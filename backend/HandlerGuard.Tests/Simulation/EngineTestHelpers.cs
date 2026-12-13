using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Tests.Simulation;

internal static class EngineTestHelpers
{
    public static readonly DateTimeOffset Epoch = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    public static SimulationEngine NewEngine(ulong seed = 1, Action<SimulationOptions>? configure = null, bool start = true)
    {
        var options = new SimulationOptions { Seed = seed };
        configure?.Invoke(options);
        var engine = new SimulationEngine(options, () => Epoch);
        if (start)
        {
            engine.Start();
        }

        return engine;
    }

    /// <summary>Ticks until <paramref name="done"/> returns true; fails the test if it takes longer than <paramref name="maxSeconds"/> simulated seconds.</summary>
    public static double RunUntil(SimulationEngine engine, Func<SimulationEngine, bool> done, double maxSeconds, string because = "condition")
    {
        var start = engine.SimTime;
        while (!done(engine))
        {
            if (engine.SimTime - start > maxSeconds)
            {
                throw new Xunit.Sdk.XunitException($"Timed out after {maxSeconds} simulated s waiting for {because}; state={engine.State}, t={engine.SimTime:F1}.");
            }

            engine.Tick();
        }

        return engine.SimTime - start;
    }

    public static void Run(SimulationEngine engine, double seconds)
    {
        var ticks = (int)Math.Round(seconds / engine.Options.TickSeconds);
        for (var i = 0; i < ticks; i++)
        {
            engine.Tick();
        }
    }

    public static IEnumerable<TelemetrySample> Window(SimulationEngine engine, double seconds) =>
        engine.RecentTelemetry.Where(s => s.SimTime > engine.SimTime - seconds);
}
