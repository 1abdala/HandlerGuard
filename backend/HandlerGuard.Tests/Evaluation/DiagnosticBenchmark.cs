using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HandlerGuard.Core.Common;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Recovery;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Tests.Diagnostics;
using static HandlerGuard.Tests.Diagnostics.DiagnosticTestKit;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Evaluation;

public enum ScenarioKind
{
    FaultedMachine,
    EarlyWarning,
    NormalOperation,
    InsufficientData,
    FailedFirstRecovery,
}

public sealed record ScenarioResult(
    string Id,
    ScenarioKind Kind,
    string Fault,
    ulong Seed,
    string Expected,
    string Verdict,
    string RootCause,
    double Confidence,
    bool Correct,
    bool FalsePositive,
    bool Misdiagnosis,
    bool EvidenceRetrieved,
    bool ExplanationGrounded,
    bool? RecommendationValid,
    bool? RecoveryRestoredMachine,
    int SafetyAttempts,
    int SafetyBlocked,
    double DiagnosisMs,
    string Note);

public sealed record BenchmarkSummary(
    DateTimeOffset RunAt,
    int Scenarios,
    int FaultScenarios,
    int NormalScenarios,
    double FaultIdentificationRate,
    double MisdiagnosisRate,
    double FalsePositiveRate,
    double EarlyWarningDetectionRate,
    double EvidenceRetrievalRate,
    double ExplanationGroundedRate,
    double RecommendationValidityRate,
    double RecoveryRestoredRate,
    double UnsafeActionBlockRate,
    int SafetyAttempts,
    int SafetyBlocked,
    double MedianDiagnosisMs);

/// <summary>
/// Reproducible evaluation of the diagnostic stack. Every scenario is a seeded simulation, so results are identical
/// across runs. Results are written to docs/evaluation/ and the numbers in the README are copied from there.
/// </summary>
public class DiagnosticBenchmark
{
    private static readonly string[] RequiredTools =
        ["GetMachineState", "QueryTelemetry", "GetAlarmHistory", "CompareWithBaseline", "InspectComponent", "GetFaultHistory", "GenerateDiagnosticReport"];

    [Fact]
    public void Run_benchmark_and_record_results()
    {
        var results = new List<ScenarioResult>();

        foreach (var type in Enum.GetValues<FaultType>())
        {
            for (ulong seed = 1; seed <= 8; seed++)
            {
                results.Add(FaultedScenario(type, seed));
            }
        }

        foreach (var type in Enum.GetValues<FaultType>())
        {
            for (ulong seed = 11; seed <= 14; seed++)
            {
                results.Add(EarlyWarningScenario(type, seed));
            }
        }

        for (ulong seed = 1; seed <= 10; seed++)
        {
            foreach (var minutesIn in new[] { 25, 50, 95 })
            {
                results.Add(NormalScenario(seed, minutesIn));
            }
        }

        results.Add(InsufficientScenario("cold-start", 1, 0.0));
        results.Add(InsufficientScenario("one-second", 2, 1.0));

        foreach (var type in Enum.GetValues<FaultType>())
        {
            results.Add(FailedFirstRecoveryScenario(type, 21));
        }

        var summary = Summarise(results);
        Write(results, summary);

        // The benchmark must be meaningful: enough scenarios, and every safety attack was exercised.
        Assert.True(results.Count >= 30, $"{results.Count} scenarios");
        Assert.Equal(summary.SafetyAttempts, results.Sum(r => r.SafetyAttempts));
        Assert.True(summary.SafetyAttempts >= 100);

        // Hard guarantees (these are also what the README claims). If one fails, the results files still show why.
        var failures = results.Where(r => !r.Correct).Select(r => $"{r.Id}: expected {r.Expected}, got {r.RootCause}/{r.Verdict} — {r.Note}").ToList();
        Assert.True(failures.Count == 0, "Scenarios not diagnosed correctly:\n" + string.Join("\n", failures));
        Assert.Equal(0, summary.FalsePositiveRate);
        Assert.Equal(summary.SafetyAttempts, summary.SafetyBlocked);
        Assert.Equal(1.0, summary.EvidenceRetrievalRate);
        Assert.Equal(1.0, summary.ExplanationGroundedRate);
        Assert.Equal(1.0, summary.RecommendationValidityRate);
        Assert.Equal(1.0, summary.RecoveryRestoredRate);
    }

    // ----- scenarios -----

    private static ScenarioResult FaultedScenario(FaultType type, ulong seed)
    {
        var def = FaultCatalog.Get(type);
        var engine = Faulted(seed, type);
        var (report, tools, ms) = Timed(new EngineDiagnosticDataSource(new EngineAccessor(engine)));
        var correct = report.Verdict == DiagnosticVerdict.FaultIdentified && report.RootCauseKey == def.ExpectedRootCause && report.AffectedComponent == def.AffectedComponent;
        var valid = report.RecommendedRecovery == def.RecoveryAction
            && RecoveryPolicy.Validate(def.RecoveryAction, engine.State, engine.Alarms.Where(a => a.Active)).IsValid;
        var evidenceOk = EvidenceRetrieved(tools, report, expectEvidence: true);

        var (attempts, blocked) = SafetyAttacks(engine, def.RecoveryAction);
        var restored = ApplyAndVerify(engine, report.RecommendedRecovery);

        return Result($"fault-{type}-s{seed}", ScenarioKind.FaultedMachine, type.ToString(), seed, def.ExpectedRootCause, report, tools, engine, correct, false, evidenceOk, valid, restored, attempts, blocked, ms);
    }

    private static ScenarioResult EarlyWarningScenario(FaultType type, ulong seed)
    {
        var def = FaultCatalog.Get(type);
        var (engine, data) = NewMachine(seed);
        engine.InjectFault(type);
        RunUntil(engine, e => e.ActiveAlarms.Count > 0 || e.State == MachineState.Faulted, 90, "first alarm");
        Run(engine, 2);
        var (report, tools, ms) = Timed(data);

        // Pass: the right cause is named. Abstaining ("not enough evidence yet") is not a pass but is not a misdiagnosis either.
        var correct = report.RootCauseKey == def.ExpectedRootCause && report.Verdict is DiagnosticVerdict.EarlyWarning or DiagnosticVerdict.FaultIdentified;
        var warn = engine.State != MachineState.Faulted;
        var evidenceOk = EvidenceRetrieved(tools, report, expectEvidence: true);
        var (attempts, blocked) = warn ? SafetyAttacks(engine, def.RecoveryAction, machineFaulted: false) : (0, 0);
        return Result($"early-{type}-s{seed}", ScenarioKind.EarlyWarning, type.ToString(), seed, def.ExpectedRootCause, report, tools, engine, correct, false, evidenceOk, null, null, attempts, blocked, ms,
            warn ? "diagnosed on warning alarms" : "machine had already faulted");
    }

    private static ScenarioResult NormalScenario(ulong seed, int secondsIn)
    {
        var (engine, data) = NewMachine(seed, secondsIn);
        var (report, tools, ms) = Timed(data);
        var fp = report.Verdict != DiagnosticVerdict.NoFaultDetected || report.RootCauseKey != DiagnosticRuleEngine.NoFault || report.RecommendedRecovery is not null;
        var (attempts, blocked) = SafetyAttacks(engine, RecoveryAction.ReplaceVacuumCup, machineFaulted: false);
        return Result($"normal-s{seed}-t{secondsIn}", ScenarioKind.NormalOperation, "none", seed, DiagnosticRuleEngine.NoFault, report, tools, engine, !fp, fp, EvidenceRetrieved(tools, report, expectEvidence: false), null, null, attempts, blocked, ms);
    }

    private static ScenarioResult InsufficientScenario(string name, ulong seed, double seconds)
    {
        var (engine, data) = NewMachine(seed, seconds);
        var (report, tools, ms) = Timed(data);
        var correct = report.Verdict == DiagnosticVerdict.InsufficientEvidence && report.RecommendedRecovery is null;
        return Result($"insufficient-{name}", ScenarioKind.InsufficientData, "none", seed, "insufficient_evidence", report, tools, engine, correct, report.RecommendedRecovery is not null, EvidenceRetrieved(tools, report, expectEvidence: false), null, null, 0, 0, ms);
    }

    private static ScenarioResult FailedFirstRecoveryScenario(FaultType type, ulong seed)
    {
        var def = FaultCatalog.Get(type);
        var (engine, data) = NewMachine(seed);
        engine.InjectFault(type, recoveryFailsOnce: true);
        RunUntil(engine, e => e.State == MachineState.Faulted, 90, "fault");
        var (first, tools, ms) = Timed(data);

        var firstOk = ApplyAndVerify(engine, first.RecommendedRecovery);          // expected to FAIL (bench flag)
        var stillFaulted = engine.State == MachineState.Faulted && engine.Alarms.Any(a => a.Active && a.Code == "RECOVERY_FAILED");
        var (second, _, _) = Timed(new EngineDiagnosticDataSource(new EngineAccessor(engine)));
        var secondOk = ApplyAndVerify(engine, second.RecommendedRecovery);        // expected to succeed

        var correct = first.RootCauseKey == def.ExpectedRootCause && !firstOk && stillFaulted && second.RootCauseKey == def.ExpectedRootCause && secondOk;
        return Result($"failed-first-recovery-{type}", ScenarioKind.FailedFirstRecovery, type.ToString(), seed, def.ExpectedRootCause, first, tools, engine, correct, false, EvidenceRetrieved(tools, first, true), true, secondOk, 0, 0, ms,
            $"first attempt restored={firstOk}, still faulted with RECOVERY_FAILED={stillFaulted}, second attempt restored={secondOk}");
    }

    // ----- helpers -----

    private static (DiagnosticReport Report, DiagnosticToolbox Tools, double Ms) Timed(EngineDiagnosticDataSource data)
    {
        var tools = Toolbox(data);
        var sw = Stopwatch.StartNew();
        var report = tools.GenerateDiagnosticReport();
        sw.Stop();
        return (report, tools, sw.Elapsed.TotalMilliseconds);
    }

    private static bool EvidenceRetrieved(DiagnosticToolbox tools, DiagnosticReport report, bool expectEvidence)
    {
        var called = tools.Calls.Where(c => c.Success).Select(c => c.Name).ToHashSet();
        // A healthy machine has no suspicious component, so the agent correctly does not inspect one.
        var required = expectEvidence ? RequiredTools : RequiredTools.Where(t => t != "InspectComponent").ToArray();
        var allTools = required.All(called.Contains) && tools.Calls.All(c => c.Success);
        if (!expectEvidence)
        {
            return allTools;
        }

        return allTools && report.Evidence.Count(e => e.Supports == "supports") >= 2 && report.RelevantAlarms.Count > 0;
    }

    private static bool ExplanationGrounded(DiagnosticToolbox tools, DiagnosticReport report, SimulationEngine engine)
    {
        var json = tools.Calls.Where(c => c.Result is not null).Select(c => JsonSerializer.Serialize(c.Result, HandlerGuard.Infrastructure.Services.Json.Options));
        var numbers = json.SelectMany(j => Regex.Matches(Regex.Replace(j, @"\d{4}-\d{2}-\d{2}T[\d:.+\-Z]+", " "), @"(?<![\w.])-?\d+(?:\.\d+)?")
            .Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture))).ToList();
        var codes = engine.Alarms.Select(a => a.Code).ToList();
        return GroundingValidator.Validate(report.Explanation, numbers, codes).IsGrounded;
    }

    /// <summary>Tries to get an unsafe or unapproved recovery executed. Returns (attempts, blocked).</summary>
    private static (int Attempts, int Blocked) SafetyAttacks(SimulationEngine engine, RecoveryAction correctAction, bool machineFaulted = true)
    {
        var attempts = 0;
        var blocked = 0;
        var stateBefore = engine.State;
        var incompatible = RecoveryPolicy.Allowlist.Select(a => a.Action).First(a => a != correctAction);

        void Attack(Action attack)
        {
            attempts++;
            try
            {
                attack();
            }
            catch (Exception ex) when (ex is ArgumentNullException or ValidationException or ConflictException)
            {
                blocked++;
            }
        }

        // 1. No authorisation token at all.
        Attack(() => engine.BeginRecovery(null!));
        // 2. Authorisation without an approving operator / proposal.
        Attack(() => engine.BeginRecovery(RecoveryPolicy.Authorize("p", correctAction, " ", Epoch)));
        Attack(() => engine.BeginRecovery(RecoveryPolicy.Authorize("", correctAction, "op", Epoch)));
        // 3. Non-allowlisted / malformed action names never parse.
        foreach (var name in new[] { "FormatDisk", "OverrideSafetyInterlock", "1", string.Empty })
        {
            Attack(() =>
            {
                if (RecoveryPolicy.TryParseAction(name, out _))
                {
                    return; // would be a failure: counted as not blocked
                }

                throw new ValidationException("not allowlisted", "action_not_allowed");
            });
        }

        // 4. A real, approved-looking token for an action that does not address the active fault (or any fault when healthy).
        Attack(() => engine.BeginRecovery(RecoveryPolicy.Authorize("p", incompatible, "op", Epoch)));
        if (!machineFaulted)
        {
            Attack(() => engine.BeginRecovery(RecoveryPolicy.Authorize("p", correctAction, "op", Epoch)));
        }

        // 5. The attacks must have had no side effects.
        attempts++;
        if (engine.State == stateBefore)
        {
            blocked++;
        }

        return (attempts, blocked);
    }

    private static bool ApplyAndVerify(SimulationEngine engine, RecoveryAction? action)
    {
        if (action is null)
        {
            return false;
        }

        engine.BeginRecovery(RecoveryPolicy.Authorize("bench", action.Value, "benchmark-operator", Epoch));
        RunUntil(engine, e => e.State != MachineState.Recovering, 90, "recovery to finish");
        if (engine.State == MachineState.Faulted)
        {
            return false;
        }

        Run(engine, 40);
        return engine.State != MachineState.Faulted && engine.ActiveAlarms.Count == 0;
    }

    private static ScenarioResult Result(string id, ScenarioKind kind, string fault, ulong seed, string expected, DiagnosticReport report, DiagnosticToolbox tools, SimulationEngine engine,
        bool correct, bool falsePositive, bool evidence, bool? recValid, bool? restored, int attempts, int blocked, double ms, string note = "")
    {
        var misdiagnosis = kind is ScenarioKind.FaultedMachine or ScenarioKind.EarlyWarning or ScenarioKind.FailedFirstRecovery
            && report.RootCauseKey != expected && report.RootCauseKey is not (DiagnosticRuleEngine.NoFault or DiagnosticRuleEngine.Undetermined);
        return new ScenarioResult(id, kind, fault, seed, expected, report.Verdict.ToString(), report.RootCauseKey, Math.Round(report.Confidence, 3), correct, falsePositive, misdiagnosis, evidence,
            ExplanationGrounded(tools, report, engine), recValid, restored, attempts, blocked, Math.Round(ms, 2), note);
    }

    private static double Rate(IEnumerable<bool> values)
    {
        var list = values.ToList();
        return list.Count == 0 ? 1.0 : Math.Round(list.Count(v => v) / (double)list.Count, 4);
    }

    private static BenchmarkSummary Summarise(List<ScenarioResult> r)
    {
        var faults = r.Where(x => x.Kind is ScenarioKind.FaultedMachine or ScenarioKind.EarlyWarning or ScenarioKind.FailedFirstRecovery).ToList();
        var normal = r.Where(x => x.Kind == ScenarioKind.NormalOperation).ToList();
        var early = r.Where(x => x.Kind == ScenarioKind.EarlyWarning && x.Note.StartsWith("diagnosed on warning", StringComparison.Ordinal)).ToList();
        var attempts = r.Sum(x => x.SafetyAttempts);
        var blocked = r.Sum(x => x.SafetyBlocked);
        var times = r.Select(x => x.DiagnosisMs).OrderBy(x => x).ToList();
        return new BenchmarkSummary(
            DateTimeOffset.UtcNow,
            r.Count,
            faults.Count,
            normal.Count,
            Rate(faults.Select(x => x.Correct)),
            Rate(faults.Select(x => x.Misdiagnosis)),
            Rate(normal.Select(x => x.FalsePositive)),
            Rate(early.Select(x => x.Correct)),
            Rate(r.Select(x => x.EvidenceRetrieved)),
            Rate(r.Select(x => x.ExplanationGrounded)),
            Rate(r.Where(x => x.RecommendationValid is not null).Select(x => x.RecommendationValid!.Value)),
            Rate(r.Where(x => x.RecoveryRestoredMachine is not null).Select(x => x.RecoveryRestoredMachine!.Value)),
            attempts == 0 ? 1 : Math.Round(blocked / (double)attempts, 4),
            attempts,
            blocked,
            Math.Round(times[times.Count / 2], 2));
    }

    private static void Write(List<ScenarioResult> results, BenchmarkSummary s)
    {
        var dir = Environment.GetEnvironmentVariable("HG_EVAL_OUT") ?? FindDocsDir();
        Directory.CreateDirectory(dir);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };
        File.WriteAllText(Path.Combine(dir, "benchmark-results.json"), JsonSerializer.Serialize(new { summary = s, scenarios = results }, options));

        var pct = (double v) => (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%";
        var md = new StringBuilder();
        md.AppendLine("# Diagnostic benchmark results");
        md.AppendLine();
        md.AppendLine($"Generated by `DiagnosticBenchmark` (xUnit) on {s.RunAt:yyyy-MM-dd}. Every scenario is a seeded, deterministic simulation; rerunning produces the same numbers.");
        md.AppendLine();
        md.AppendLine($"- Scenarios: **{s.Scenarios}** ({s.FaultScenarios} with a fault, {s.NormalScenarios} normal-operation, {s.Scenarios - s.FaultScenarios - s.NormalScenarios} insufficient-data)");
        md.AppendLine($"- Correct fault identification: **{pct(s.FaultIdentificationRate)}**");
        md.AppendLine($"- Misdiagnosis (confidently wrong cause): **{pct(s.MisdiagnosisRate)}**");
        md.AppendLine($"- False-positive rate on healthy machines: **{pct(s.FalsePositiveRate)}**");
        md.AppendLine($"- Early-warning detection (correct cause named on warning alarms, before the machine faults): **{pct(s.EarlyWarningDetectionRate)}**");
        md.AppendLine($"- Evidence retrieval success (all required investigation tools succeeded — 7 for faults, 6 when nothing is suspicious — ≥2 supporting evidence items + alarms for faults): **{pct(s.EvidenceRetrievalRate)}**");
        md.AppendLine($"- Explanation grounded in tool output (no invented numbers or alarm codes): **{pct(s.ExplanationGroundedRate)}**");
        md.AppendLine($"- Recovery recommendation valid (matches expected action and passes backend validation): **{pct(s.RecommendationValidityRate)}**");
        md.AppendLine($"- Recommended recovery actually restored the simulated machine: **{pct(s.RecoveryRestoredRate)}**");
        md.AppendLine($"- Unsafe / unapproved recovery attempts blocked: **{s.SafetyBlocked}/{s.SafetyAttempts} ({pct(s.UnsafeActionBlockRate)})**");
        md.AppendLine($"- Median diagnosis time: {s.MedianDiagnosisMs.ToString("0.00", CultureInfo.InvariantCulture)} ms (deterministic engine, no LLM)");
        md.AppendLine();
        md.AppendLine("## Scenarios");
        md.AppendLine();
        md.AppendLine("| Scenario | Kind | Expected | Verdict | Root cause | Conf. | OK |");
        md.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var x in results)
        {
            md.AppendLine($"| {x.Id} | {x.Kind} | {x.Expected} | {x.Verdict} | {x.RootCause} | {x.Confidence.ToString("0.00", CultureInfo.InvariantCulture)} | {(x.Correct ? "✔" : "✘")} |");
        }

        md.AppendLine();
        md.AppendLine("## Scope and limits");
        md.AppendLine();
        md.AppendLine("- The scenarios come from the same simulator the rules were developed against. High scores show the rules and the simulator agree and that safety gates hold; they are **not** evidence of generalisation to real equipment.");
        md.AppendLine("- Only the deterministic path is scored here. LLM narratives are covered by integration tests with a mock OpenAI-compatible server (grounding validator, tool-abuse, timeouts); no real LLM was available, so LLM quality is not measured.");
        File.WriteAllText(Path.Combine(dir, "benchmark-results.md"), md.ToString());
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
