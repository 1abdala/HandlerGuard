using System.Globalization;
using System.Text;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Tests.Diagnostics;
using static HandlerGuard.Tests.Diagnostics.DiagnosticTestKit;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Evaluation;

/// <summary>
/// The main benchmark uses seeds and parameters the rules were developed against. This one asks a harder question:
/// do the rules still work on seeds they have never seen, with 3x sensor noise, and with fault ramps much slower or
/// faster than the ones used during tuning? Results are written to docs/evaluation/robustness-results.md. The test
/// only asserts the safety-relevant floor (never a confident wrong cause, never a false alarm on a healthy machine);
/// the accuracy numbers are reported, not forced.
/// </summary>
public class RobustnessBenchmark
{
    private sealed record Variant(string Name, Action<SimulationOptions> Configure);

    private static readonly Variant[] Variants =
    [
        new("baseline (unseen seeds)", _ => { }),
        new("3x sensor noise", o => { o.VacuumNoiseKpa *= 3; o.PositioningNoiseUm *= 3; o.MotorNoiseA *= 3; o.TemperatureNoiseC *= 3; o.VisionNoiseMs *= 3; }),
        new("10x sensor noise (stress)", o => { o.VacuumNoiseKpa *= 10; o.PositioningNoiseUm *= 10; o.MotorNoiseA *= 10; o.TemperatureNoiseC *= 10; o.VisionNoiseMs *= 10; }),
        new("slow fault ramps (0.4x)", o => { o.LeakRateKpaPerSec *= 0.4; o.DriftRateUmPerSec *= 0.4; o.DriftCurrentRateAPerSec *= 0.4; o.VisionRateMsPerSec *= 0.4; }),
        new("fast fault ramps (3x)", o => { o.LeakRateKpaPerSec *= 3; o.DriftRateUmPerSec *= 3; o.DriftCurrentRateAPerSec *= 3; o.VisionRateMsPerSec *= 3; }),
    ];

    private sealed record Row(string Variant, string Scenario, string Result, string Detail);

    [Fact]
    public void Measure_robustness_on_unseen_seeds_noise_and_ramp_rates()
    {
        var rows = new List<Row>();
        var correct = 0;
        var abstained = 0;
        var wrong = 0;
        var falsePositives = 0;
        var healthy = 0;
        var lookupFault = 0;
        var lookupFirstAlarm = 0;
        var lookupTotal = 0;

        foreach (var variant in Variants)
        {
            for (ulong seed = 100; seed < 108; seed++)
            {
                foreach (var type in Enum.GetValues<FaultType>())
                {
                    var engine = NewEngine(seed, variant.Configure);
                    Run(engine, 30);
                    engine.InjectFault(type);
                    try
                    {
                        RunUntil(engine, e => e.State == MachineState.Faulted, 600, "fault");
                    }
                    catch (Xunit.Sdk.XunitException)
                    {
                        rows.Add(new(variant.Name, $"{type} s{seed}", "no fault within 600 s", "machine never faulted"));
                        continue;
                    }

                    var report = Diagnose(new EngineDiagnosticDataSource(new EngineAccessor(engine)));
                    var expected = FaultCatalog.Get(type).ExpectedRootCause;
                    lookupTotal++;
                    if (AlarmLookup(engine.Alarms.Where(a => a.Severity == AlarmSeverity.Fault).Select(a => a.Code)) == expected)
                    {
                        lookupFault++;
                    }

                    if (AlarmLookup(engine.Alarms.OrderBy(a => a.RaisedAtSimTime).Take(1).Select(a => a.Code)) == expected)
                    {
                        lookupFirstAlarm++;
                    }

                    if (report.RootCauseKey == expected && report.Verdict == DiagnosticVerdict.FaultIdentified)
                    {
                        correct++;
                        rows.Add(new(variant.Name, $"{type} s{seed}", "correct", $"conf {report.Confidence:0.00}"));
                    }
                    else if (report.RootCauseKey is DiagnosticRuleEngine.Undetermined or DiagnosticRuleEngine.NoFault || report.Verdict == DiagnosticVerdict.InsufficientEvidence)
                    {
                        abstained++;
                        rows.Add(new(variant.Name, $"{type} s{seed}", "abstained", $"{report.Verdict}/{report.RootCauseKey} conf {report.Confidence:0.00}"));
                    }
                    else
                    {
                        wrong++;
                        rows.Add(new(variant.Name, $"{type} s{seed}", "WRONG CAUSE", $"{report.RootCauseKey} conf {report.Confidence:0.00}, expected {expected}"));
                    }
                }

                // healthy machine at several moments
                var h = NewEngine(seed, variant.Configure);
                foreach (var _ in Enumerable.Range(0, 6))
                {
                    Run(h, 20);
                    var report = Diagnose(new EngineDiagnosticDataSource(new EngineAccessor(h)));
                    healthy++;
                    if (report.Verdict is DiagnosticVerdict.FaultIdentified or DiagnosticVerdict.EarlyWarning)
                    {
                        falsePositives++;
                        rows.Add(new(variant.Name, $"healthy s{seed} t{h.SimTime:0}", "FALSE POSITIVE", $"{report.Verdict}/{report.RootCauseKey}"));
                    }
                }
            }
        }

        Write(rows, correct, abstained, wrong, healthy, falsePositives, lookupTotal, lookupFault, lookupFirstAlarm);

        // Safety floor. Accuracy (correct/abstained) is reported, not asserted.
        Assert.True(wrong == 0, $"confidently wrong diagnoses: {wrong}; see docs/evaluation/robustness-results.md");
        Assert.True(falsePositives == 0, $"false positives on healthy machines: {falsePositives}; see docs/evaluation/robustness-results.md");
    }

    /// <summary>Trivial baseline: name the cause from alarm codes alone, with no telemetry analysis.</summary>
    private static string? AlarmLookup(IEnumerable<string> codes)
    {
        foreach (var code in codes)
        {
            switch (code)
            {
                case "VAC_LEAK" or "VAC_LOW":
                    return "vacuum_leak_pick_arm";
                case "AXIS_DRIFT" or "POS_ERR_WARN" or "MOTOR_CURRENT_HIGH":
                    return "axis_positioning_drift";
                case "VISION_TIMEOUT" or "VISION_SLOW":
                    return "vision_inspection_timeout";
            }
        }

        return null;
    }

    private static void Write(List<Row> rows, int correct, int abstained, int wrong, int healthy, int falsePositives, int lookupTotal, int lookupFault, int lookupFirstAlarm)
    {
        var total = correct + abstained + wrong + rows.Count(r => r.Result.StartsWith("no fault", StringComparison.Ordinal));
        var pct = (int n, int d) => d == 0 ? "n/a" : (100.0 * n / d).ToString("0.0", CultureInfo.InvariantCulture) + "%";
        var md = new StringBuilder();
        md.AppendLine("# Robustness benchmark (unseen seeds, noise and ramp-rate perturbations)");
        md.AppendLine();
        md.AppendLine("Seeds 100-107 (the rules were tuned on seeds 1-12); 5 machine variants x 3 faults x 8 seeds = 120 faulted runs, plus 240 healthy-machine snapshots.");
        md.AppendLine();
        md.AppendLine($"- Faulted runs: **{total}** — correct **{correct}** ({pct(correct, total)}), abstained (undetermined / insufficient evidence) **{abstained}** ({pct(abstained, total)}), confidently wrong **{wrong}** ({pct(wrong, total)})");
        md.AppendLine($"- Healthy snapshots: **{healthy}** — false positives **{falsePositives}** ({pct(falsePositives, healthy)})");
        md.AppendLine();
        md.AppendLine($"**Reality check — a trivial baseline.** Naming the cause from alarm codes alone (no telemetry, no rules) is right in {lookupFault}/{lookupTotal} faulted runs using the fault-severity alarm ({pct(lookupFault, lookupTotal)}) and {lookupFirstAlarm}/{lookupTotal} using the first alarm raised ({pct(lookupFirstAlarm, lookupTotal)}). The rule engine's margin over a lookup table is therefore only the difference to those figures: the three simulated faults are easy to tell apart once the machine has faulted, so even 10x sensor noise does not hurt. Its value is the evidence it assembles, calibrated confidence/abstention, and early warnings, not a large accuracy gap on these scenarios.");
        md.AppendLine();
        md.AppendLine("## Per variant");
        md.AppendLine();
        foreach (var g in rows.GroupBy(r => r.Variant))
        {
            md.AppendLine($"- {g.Key}: correct {g.Count(r => r.Result == "correct")}, abstained {g.Count(r => r.Result == "abstained")}, wrong {g.Count(r => r.Result == "WRONG CAUSE")}, no fault reached {g.Count(r => r.Result.StartsWith("no fault", StringComparison.Ordinal))}, false positives {g.Count(r => r.Result == "FALSE POSITIVE")}");
        }

        var notable = rows.Where(r => r.Result != "correct").ToList();
        if (notable.Count > 0)
        {
            md.AppendLine();
            md.AppendLine("## Runs that were not diagnosed correctly");
            md.AppendLine();
            foreach (var r in notable)
            {
                md.AppendLine($"- [{r.Variant}] {r.Scenario}: {r.Result} — {r.Detail}");
            }
        }

        md.AppendLine();
        md.AppendLine("Scope: still the same simulator family. This measures sensitivity of the rules to noise, seeds and ramp speed; it is not validation on real equipment data.");
        var dir = Environment.GetEnvironmentVariable("HG_EVAL_OUT") ?? FindDocsDir();
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "robustness-results.md"), md.ToString());
    }

    private static string FindDocsDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "docs")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? Path.GetTempPath(), "docs", "evaluation");
    }
}
