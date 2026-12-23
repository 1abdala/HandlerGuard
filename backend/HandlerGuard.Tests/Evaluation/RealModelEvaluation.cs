using System.Globalization;
using System.Text;
using System.Text.Json;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Monitoring;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Infrastructure.Agent;
using HandlerGuard.Infrastructure.Services;
using HandlerGuard.Tests.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Evaluation;

/// <summary>Needs a running model server, so it only runs when HG_REAL_LLM_ENDPOINT is set.</summary>
public sealed class RealModelFactAttribute : FactAttribute
{
    public RealModelFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HG_REAL_LLM_ENDPOINT")))
        {
            Skip = "Set HG_REAL_LLM_ENDPOINT (see scripts/evaluate-model.ps1) to evaluate a real language model.";
        }
    }
}

/// <summary>
/// Measures a real language model on the monitor's own task: the evidence is frozen at the moment the monitor opens the
/// incident, exactly as in the application. It never fails because the model is wrong; it only records what happened.
/// </summary>
public class RealModelEvaluation
{
    public const int FirstSeed = 200;

    private sealed record Outcome(string Fault, int Seed, bool AlarmsMasked, string Opened, string Result, string RuleResult, ModelDiagnosis Model);

    private sealed class Clients : IHttpClientFactory
    {
        private readonly ServiceProvider _services = new ServiceCollection().AddHttpClient().BuildServiceProvider();

        public HttpClient CreateClient(string name) => _services.GetRequiredService<IHttpClientFactory>().CreateClient(name);
    }

    /// <summary>Alarm codes such as VAC_LEAK nearly name the cause. This view keeps the fact that an alarm exists, but not its name or text.</summary>
    internal sealed class MaskedAlarms(IDiagnosticDataSource inner) : IDiagnosticDataSource
    {
        private const string Text = "A limit was exceeded.";

        private readonly Dictionary<string, string> _names = [];

        public SimulationOptions Options => inner.Options;

        public DiagnosticState GetState()
        {
            var s = inner.GetState();
            return s with { ActiveAlarms = [.. s.ActiveAlarms.Select(Mask)], Components = [.. s.Components.Select(c => c with { Detail = c.Detail is null ? null : Text })] };
        }

        public IReadOnlyList<TelemetrySample> GetTelemetry() => inner.GetTelemetry();

        public IReadOnlyList<AlarmInfo> GetAlarms() => [.. inner.GetAlarms().Select(Mask)];

        public IReadOnlyList<MachineEvent> GetEvents() => [.. inner.GetEvents().Select(e => e.Type is EventType.AlarmRaised or EventType.AlarmCleared or EventType.MachineFaulted
            ? e with { Message = Text, Code = e.Code is null ? null : Name(e.Code) }
            : e)];

        public IReadOnlyList<FaultHistoryEntry> GetPriorFaults(int limit) => [];

        private AlarmInfo Mask(AlarmInfo a) => a with { Code = Name(a.Code), Message = Text };

        private string Name(string code) => _names.TryGetValue(code, out var n) ? n : _names[code] = $"ALARM_{_names.Count + 1}";
    }

    [Fact]
    public void Masking_removes_every_alarm_name_and_text()
    {
        foreach (var fault in Enum.GetValues<FaultType>())
        {
            var (_, data, _) = OpenIncident(fault, FirstSeed)!.Value;
            var tools = new DiagnosticToolbox(new FrozenDiagnosticDataSource(new MaskedAlarms(data)));
            tools.GetMachineState();
            tools.GetAlarmHistory();
            tools.GetFaultHistory();
            foreach (var c in Enum.GetNames<ComponentId>())
            {
                tools.InspectComponent(c);
            }

            var shown = JsonSerializer.Serialize(tools.Calls, Json.Options);
            Assert.Contains("ALARM_1", shown);
            Assert.All(FaultCatalog.Get(fault).ExpectedAlarmCodes, code => Assert.DoesNotContain(code, shown));
            Assert.DoesNotContain("exceeds", shown);
        }
    }

    [RealModelFact]
    public async Task Evaluate()
    {
        var runs = int.Parse(Environment.GetEnvironmentVariable("HG_REAL_LLM_RUNS") ?? "10", CultureInfo.InvariantCulture);
        var firstSeed = int.Parse(Environment.GetEnvironmentVariable("HG_REAL_LLM_FIRST_SEED") ?? FirstSeed.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        var options = new LlmOptions
        {
            Endpoint = Environment.GetEnvironmentVariable("HG_REAL_LLM_ENDPOINT"),
            Model = Environment.GetEnvironmentVariable("HG_REAL_LLM_MODEL"),
            ReasoningEffort = Environment.GetEnvironmentVariable("HG_REAL_LLM_REASONING"),
        };
        var limits = new ModelLimits(8, TimeSpan.FromSeconds(int.Parse(Environment.GetEnvironmentVariable("HG_REAL_LLM_TIMEOUT") ?? "120", CultureInfo.InvariantCulture)));
        var diagnoser = new ModelDiagnoser(Options.Create(options), new Clients(), TimeProvider.System, NullLogger<ModelDiagnoser>.Instance);
        var directory = EvaluationOutput.CreateDirectory();

        // One file per setting. Finished runs are kept and not repeated, so an interrupted evaluation continues where it stopped.
        var setting = string.Concat($"{options.Model}-{options.ReasoningEffort}-{limits.Timeout.TotalSeconds:0}s".Select(c => char.IsLetterOrDigit(c) ? c : '-'));
        var log = Path.Combine(directory, $"real-model-runs-{setting}.jsonl");
        var finished = File.Exists(log)
            ? (await File.ReadAllLinesAsync(log)).Where(l => l.Length > 0).Select(l => JsonSerializer.Deserialize<Outcome>(l, Json.Options)!).ToList()
            : [];

        var falseAlarms = Enumerable.Range(firstSeed, runs).Count(seed => OpenIncident(null, seed) is not null);
        var outcomes = new List<Outcome>();
        var conditions = Environment.GetEnvironmentVariable("HG_REAL_LLM_NORMAL_ONLY") == "1" ? new[] { false } : [false, true];
        foreach (var masked in conditions)
        {
            for (var seed = firstSeed; seed < firstSeed + runs; seed++)
            {
                foreach (var fault in Enum.GetValues<FaultType>())
                {
                    if (finished.Find(o => o.Fault == fault.ToString() && o.Seed == seed && o.AlarmsMasked == masked) is { } done)
                    {
                        outcomes.Add(done);
                        continue;
                    }

                    var (_, data, severity) = OpenIncident(fault, seed)!.Value;
                    var frozen = new FrozenDiagnosticDataSource(masked ? new MaskedAlarms(data) : data);
                    var expected = FaultCatalog.Get(fault).ExpectedRootCause;
                    var rules = new DiagnosticToolbox(data).GenerateDiagnosticReport().RootCauseKey;
                    var model = await diagnoser.DiagnoseAsync(frozen, [], limits, CancellationToken.None);
                    var outcome = new Outcome(fault.ToString(), seed, masked, severity.ToString(), Judge(model, expected), rules == expected ? "right" : "wrong", model);
                    outcomes.Add(outcome);

                    // Written after every run, so an interrupted evaluation still shows what it measured.
                    await File.AppendAllTextAsync(log, JsonSerializer.Serialize(outcome, Json.Options) + "\n");
                }
            }
        }

        await File.WriteAllTextAsync(Path.Combine(directory, $"real-model-results-{setting}.md"), Report(outcomes, options, limits, runs, firstSeed, falseAlarms));
        Assert.Equal(runs * 3 * conditions.Length, outcomes.Count);
    }

    private static string Judge(ModelDiagnosis m, string expected) => m.Status switch
    {
        ModelDiagnosisStatus.Completed when m.Cause == expected => "right",
        ModelDiagnosisStatus.Completed when m.Cause == ModelDiagnosis.UnknownCause => "unsure",
        ModelDiagnosisStatus.Completed => "wrong",
        ModelDiagnosisStatus.Invalid => "invalid",
        ModelDiagnosisStatus.TimedOut => "timeout",
        _ => "unavailable",
    };

    /// <summary>Runs the simulator with the monitor's detection until an incident opens; null if none does within five simulated minutes.</summary>
    private static (SimulationEngine Engine, EngineDiagnosticDataSource Data, IncidentSeverity Severity)? OpenIncident(FaultType? fault, int seed)
    {
        var engine = NewEngine((ulong)seed);
        var tracker = new IncidentTracker(new AnomalyDetector(engine.Options, 2), new IncidentTrackerSettings(2, 15, TimeSpan.FromMinutes(5)), TimeProvider.System);
        Run(engine, 30 + (seed % 12)); // the fault starts at a different point of the machine cycle each time
        if (fault is { } f)
        {
            engine.InjectFault(f);
        }

        for (var i = 0; i < 3000; i++)
        {
            engine.Tick();
            if (tracker.Observe(engine.GetSnapshot()) is { } change)
            {
                return (engine, new EngineDiagnosticDataSource(new EngineAccessor(engine)), change.Severity);
            }
        }

        return null;
    }

    private static string Report(List<Outcome> all, LlmOptions options, ModelLimits limits, int runs, int firstSeed, int falseAlarms)
    {
        var b = new StringBuilder();
        b.AppendLine("# Real language model: results").AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"Generated by `RealModelEvaluation` on {DateTime.UtcNow:yyyy-MM-dd}. Model `{options.Model}`, reasoning effort `{(string.IsNullOrWhiteSpace(options.ReasoningEffort) ? "model default" : options.ReasoningEffort)}`, temperature 0, at most {limits.MaxToolCalls} tool calls and {limits.Timeout.TotalSeconds:0} s per run.");
        b.AppendLine(CultureInfo.InvariantCulture, $"Seeds {firstSeed}-{firstSeed + runs - 1}, each with all three faults. Evidence is frozen when the monitor opens the incident ({all.Count(o => o.Opened == "Warning")} of {all.Count} opened on a warning, before the machine stopped).").AppendLine();
        foreach (var masked in all.Select(o => o.AlarmsMasked).Distinct())
        {
            var part = all.Where(o => o.AlarmsMasked == masked).ToList();
            b.AppendLine(masked ? "## Alarm names and texts hidden" : "## Normal conditions (alarm names visible, as in the application)").AppendLine();
            b.AppendLine("| Fault | Right | Wrong | Unsure | Invalid answer | Timed out | Unavailable | Median time | Slowest |").AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var g in part.GroupBy(o => o.Fault))
            {
                Row(b, g.Key, [.. g]);
            }

            Row(b, "**All**", part);
            b.AppendLine();
            b.AppendLine(CultureInfo.InvariantCulture, $"Rules on the same evidence{(masked ? " (they still see the alarm names)" : string.Empty)}: {part.Count(o => o.RuleResult == "right")} of {part.Count} right.");
            b.AppendLine(CultureInfo.InvariantCulture, $"Answers in which unsupported evidence or text was removed: {part.Count(o => o.Model.Note?.Contains("removed", StringComparison.Ordinal) == true)} of {part.Count}.");
            var wrong = part.Where(o => o.Result == "wrong").ToList();
            b.AppendLine(CultureInfo.InvariantCulture, $"Wrong answers given with high confidence: {wrong.Count(o => o.Model.Confidence == "high")} of {wrong.Count}.").AppendLine();
        }

        b.AppendLine("## Healthy machine").AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"{falseAlarms} of {runs} healthy runs (five simulated minutes each) opened an incident. The model is not called for a healthy machine.").AppendLine();
        b.AppendLine("## Technical").AppendLine();
        b.AppendLine(CultureInfo.InvariantCulture, $"- Context size the server loaded the model with: {string.Join(", ", all.Select(o => o.Model.ContextLength?.ToString(CultureInfo.InvariantCulture) ?? "unknown").Distinct())} tokens; longest prompt: {all.Max(o => o.Model.MaxPromptTokens) ?? 0} tokens.");
        b.AppendLine(CultureInfo.InvariantCulture, $"- Tool calls per run: {all.Min(o => o.Model.ToolCalls)} to {all.Max(o => o.Model.ToolCalls)}.");
        b.AppendLine("- Every run is listed in the `real-model-runs` file with the same ending.").AppendLine();
        b.AppendLine("Simulated faults from one simulator. This says nothing about real equipment.");
        return b.ToString();
    }

    private static void Row(StringBuilder b, string name, List<Outcome> runs)
    {
        var times = runs.Select(o => o.Model.DurationMs / 1000).Order().ToList();
        var median = (times[(times.Count - 1) / 2] + times[times.Count / 2]) / 2;
        string N(string r) => runs.Count(o => o.Result == r).ToString(CultureInfo.InvariantCulture);
        b.AppendLine(CultureInfo.InvariantCulture, $"| {name} | {N("right")} of {runs.Count} | {N("wrong")} | {N("unsure")} | {N("invalid")} | {N("timeout")} | {N("unavailable")} | {median:0.0} s | {times[^1]:0.0} s |");
    }
}
