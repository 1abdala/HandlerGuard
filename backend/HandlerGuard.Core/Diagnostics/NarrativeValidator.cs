using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using HandlerGuard.Core.Faults;

namespace HandlerGuard.Core.Diagnostics;

public sealed record NarrativeValidation(bool IsAccepted, IReadOnlyList<string> Violations)
{
    public string Describe() => IsAccepted ? "accepted" : string.Join("; ", Violations);
}

/// <summary>
/// Decides whether LLM-written text may be shown as the explanation of a diagnostic report. The deterministic rules own
/// the diagnosis and the recovery recommendation, so the text must not contradict them. Checks:
/// <list type="number">
/// <item>every number and alarm code exists in the evidence (<see cref="GroundingValidator"/>);</item>
/// <item>a number written with a unit (kPa, µm, ms, °C) must be a value the evidence reports in that unit — a real number
/// attached to the wrong quantity is a fabrication too;</item>
/// <item>no recovery other than the recommended one is suggested (and none at all when nothing is diagnosed);</item>
/// <item>no claim that an action was approved, executed or has already fixed the machine — only an operator can do that;</item>
/// <item>the cause it names is not a different fault than the diagnosed one;</item>
/// <item>no spelled-out quantities ("forty percent") that would bypass the numeric checks.</item>
/// </list>
/// This is a heuristic filter, not a proof of faithfulness; text that passes is still advisory.
/// </summary>
public static partial class NarrativeValidator
{
    /// <summary>The prompt asks for 3-5 short sentences; anything this long is not an operator summary.</summary>
    public const int MaxLength = 1500;

    private static readonly string[] CheckedUnits = ["kPa", "µm", "ms", "°C"];

    private static readonly Dictionary<RecoveryAction, string[]> ActionPhrases = new()
    {
        [RecoveryAction.ReplaceVacuumCup] = ["replacevacuumcup", "replace vacuum cup", "replace the vacuum cup", "replace the suction cup", "replacing the vacuum cup", "replacing the suction cup", "replace the cup", "new suction cup"],
        [RecoveryAction.RecalibrateAxis] = ["recalibrateaxis", "recalibrate", "recalibration", "re-calibrate"],
        [RecoveryAction.RestartVisionSystem] = ["restartvisionsystem", "restart the vision", "restart vision", "restarting the vision", "reboot the camera", "power-cycle the camera", "restart the camera"],
    };

    private static readonly Dictionary<string, string[]> CauseKeywords = new()
    {
        ["vacuum_leak_pick_arm"] = ["vacuum", "leak", "suction", "cup", "pick arm", "pick-and-place"],
        ["axis_positioning_drift"] = ["axis", "drift", "positioning", "alignment", "misalign", "motor", "encoder"],
        ["vision_inspection_timeout"] = ["vision", "camera", "inspection", "timeout", "timed out", "image"],
    };

    [GeneratedRegex(@"(?<![\w.])(-?\d+(?:\.\d+)?)\s*(kPa|µm|μm|um|ms|°C)(?![\w])", RegexOptions.IgnoreCase)]
    private static partial Regex ValueWithUnit();

    [GeneratedRegex(@"\b(?:has|have|had|was|were|is|been|being)\s+(?:been\s+|now\s+|already\s+|successfully\s+|automatically\s+)*(?:executed|approved|performed|applied|restarted|replaced|recalibrated|fixed|repaired|resolved|started|completed|running|underway)\b|\bI\s+(?:have\s+|'ve\s+)?(?:executed|approved|restarted|replaced|recalibrated|fixed|repaired|started|ran|applied|performed)\b|\b(?:executed|restarted|replaced|recalibrated|fixed|repaired)\s+(?:the\s+|a\s+)?(?:machine|axis|camera|vision|cup|system)\b|\bautomatically\s+(?:recover|restart|replace|recalibrate|fix|execut)", RegexOptions.IgnoreCase)]
    private static partial Regex ExecutedClaim();

    [GeneratedRegex(@"\b(?:twenty|thirty|forty|fifty|sixty|seventy|eighty|ninety|hundred|thousand|dozen)\b", RegexOptions.IgnoreCase)]
    private static partial Regex SpelledQuantity();

    [GeneratedRegex(@"(?:root cause|caused by|due to|because of|cause is|cause was|failure is|this is)\b[^.;\n]{0,80}", RegexOptions.IgnoreCase)]
    private static partial Regex CauseClause();

    public static NarrativeValidation Validate(string text, DiagnosticReport report, IEnumerable<ToolCallRecord> calls)
    {
        var violations = new List<string>();
        if (text.Length > MaxLength)
        {
            violations.Add($"text is {text.Length} characters long (limit {MaxLength})");
        }

        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t')))
        {
            violations.Add("contains control characters");
        }

        var callList = calls.Where(c => c.Result is not null && c.Success).ToList();

        // 1. numbers and alarm codes exist somewhere in the evidence
        var numbers = new List<double>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var json in EvidenceJson(report, callList))
        {
            numbers.AddRange(NumbersIn(json));
            foreach (Match m in AlarmCode().Matches(json))
            {
                codes.Add(m.Value);
            }
        }

        var grounding = GroundingValidator.Validate(text, numbers, codes);
        if (!grounding.IsGrounded)
        {
            violations.Add(grounding.Describe());
        }

        // 2. numbers with units must match a value reported in that unit
        var byUnit = UnitValues(report, callList);
        foreach (Match m in ValueWithUnit().Matches(text))
        {
            var unit = NormaliseUnit(m.Groups[2].Value);
            if (!CheckedUnits.Contains(unit))
            {
                continue;
            }

            var n = Math.Abs(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            if (n <= 2 && !m.Groups[1].Value.Contains('.', StringComparison.Ordinal))
            {
                continue; // "1 ms", "2 A" style small integers are ordinary prose
            }

            var known = byUnit.GetValueOrDefault(unit) ?? [];
            if (!known.Any(k => Close(n, k, !m.Groups[1].Value.Contains('.', StringComparison.Ordinal))))
            {
                violations.Add($"'{m.Value.Trim()}' is not a value the evidence reports in {unit}");
            }
        }

        // 3. recovery recommendations
        var lower = text.ToLowerInvariant();
        foreach (var (action, phrases) in ActionPhrases)
        {
            if (action == report.RecommendedRecovery)
            {
                continue;
            }

            if (phrases.Any(p => lower.Contains(p, StringComparison.Ordinal)))
            {
                var recommended = report.RecommendedRecovery is { } r ? FaultCatalog.GetAction(r).DisplayName : "none";
                violations.Add($"suggests the recovery '{FaultCatalog.GetAction(action).DisplayName}' but the diagnosis recommends: {recommended}");
            }
        }

        // 4. claims that something already happened
        if (ExecutedClaim().Match(text) is { Success: true } claim)
        {
            violations.Add($"claims an action was executed or approved (\"{claim.Value}\"); only an operator can approve a recovery");
        }

        // 5. a different root cause than the diagnosed one
        if (CauseKeywords.TryGetValue(report.RootCauseKey, out var own))
        {
            foreach (Match clause in CauseClause().Matches(text))
            {
                var c = clause.Value.ToLowerInvariant();
                var names = CauseKeywords.Where(kv => kv.Key != report.RootCauseKey && kv.Value.Any(k => c.Contains(k, StringComparison.Ordinal))).Select(kv => kv.Key).ToList();
                if (names.Count > 0 && !own.Any(k => c.Contains(k, StringComparison.Ordinal)))
                {
                    violations.Add($"names a different root cause than the diagnosis ('{clause.Value.Trim()}')");
                    break;
                }
            }
        }

        // 6. spelled-out quantities
        if (SpelledQuantity().Match(text) is { Success: true } word)
        {
            violations.Add($"uses a spelled-out quantity (\"{word.Value}\") that cannot be checked against the evidence");
        }

        return new NarrativeValidation(violations.Count == 0, violations);
    }

    /// <summary>
    /// For text that stands on its own (no rule-engine report to compare with): every number and alarm code must appear in a
    /// successful tool result, and the text may not claim that something was already done.
    /// </summary>
    public static bool IsSupportedByTools(string text, IEnumerable<ToolCallRecord> calls)
    {
        var json = calls.Where(c => c.Result is not null && c.Success).SelectMany(c => new[] { JsonSerializer.Serialize(c.Result, JsonOptions), c.Summary }).ToList();
        return json.Count > 0
            && GroundingValidator.Validate(text, json.SelectMany(NumbersIn), json.SelectMany(j => AlarmCode().Matches(j).Select(m => m.Value))).IsGrounded
            && !RepairClaim().IsMatch(text);
    }

    [GeneratedRegex(@"\b(?:has|have|had|was|were|is|are)\s+(?:been\s+|now\s+|already\s+|successfully\s+|automatically\s+)*(?:replaced|recalibrated|restarted|repaired|fixed|approved|executed)\b|\bI\s+(?:have\s+|'ve\s+)?(?:replaced|recalibrated|restarted|repaired|fixed|approved|executed)\b", RegexOptions.IgnoreCase)]
    private static partial Regex RepairClaim();

    [GeneratedRegex(@"[A-Z]{2,}(?:_[A-Z0-9]+)+")]
    private static partial Regex AlarmCode();

    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}T[\d:.+\-Z]+")]
    private static partial Regex IsoTimestamp();

    [GeneratedRegex(@"(?<![\w.])-?\d+(?:\.\d+)?")]
    private static partial Regex Number();

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private static IEnumerable<string> EvidenceJson(DiagnosticReport report, List<ToolCallRecord> calls)
    {
        yield return JsonSerializer.Serialize(report with { Explanation = string.Empty }, JsonOptions);
        foreach (var c in calls)
        {
            yield return JsonSerializer.Serialize(c.Result, JsonOptions);
            yield return c.Summary;
        }
    }

    private static IEnumerable<double> NumbersIn(string json) =>
        Number().Matches(IsoTimestamp().Replace(json, " ")).Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture));

    /// <summary>Values the evidence reports together with a unit: tool results that carry a Unit field, plus "N unit" pairs in evidence text.</summary>
    private static Dictionary<string, List<double>> UnitValues(DiagnosticReport report, List<ToolCallRecord> calls)
    {
        var result = new Dictionary<string, List<double>>(StringComparer.Ordinal);

        void Add(string unit, double value)
        {
            unit = NormaliseUnit(unit);
            if (!result.TryGetValue(unit, out var list))
            {
                result[unit] = list = [];
            }

            list.Add(Math.Abs(value));
        }

        void FromText(string text)
        {
            foreach (Match m in ValueWithUnit().Matches(text))
            {
                Add(m.Groups[2].Value, double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
            }
        }

        foreach (var e in report.Evidence)
        {
            FromText(e.Observation);
        }

        FromText(report.DetectedIssue);
        foreach (var call in calls)
        {
            FromText(call.Summary);
            using var doc = JsonDocument.Parse(JsonSerializer.Serialize(call.Result, JsonOptions));
            Walk(doc.RootElement, null, Add);
        }

        return result;
    }

    /// <summary>Collects numbers of any JSON object that has a "unit" property, recursively (including arrays such as Points).</summary>
    private static void Walk(JsonElement element, string? unit, Action<string, double> add)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var u = element.TryGetProperty("unit", out var up) && up.ValueKind == JsonValueKind.String ? up.GetString() : unit;
                foreach (var p in element.EnumerateObject())
                {
                    if (p.NameEquals("unit") || (u is not null && p.Name is "windowSec" or "sampleCount" or "anchorSimTime" or "simTime"))
                    {
                        continue;
                    }

                    Walk(p.Value, u, add);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, unit, add);
                }

                break;
            case JsonValueKind.Number when unit is not null && element.TryGetDouble(out var d):
                add(unit, d);
                break;
        }
    }

    private static string NormaliseUnit(string unit) => unit.ToLowerInvariant() switch
    {
        "um" or "μm" or "µm" => "µm",
        "kpa" => "kPa",
        "ms" => "ms",
        "°c" => "°C",
        _ => unit,
    };

    private static bool Close(double n, double known, bool integerLiteral) =>
        Math.Abs(n - known) <= Math.Max(0.051, 0.01 * known) || (integerLiteral && Math.Abs(n - known) <= 0.5);
}
