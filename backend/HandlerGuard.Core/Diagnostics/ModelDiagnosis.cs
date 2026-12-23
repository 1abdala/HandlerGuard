using System.Text.Json;
using HandlerGuard.Core.Faults;

namespace HandlerGuard.Core.Diagnostics;

public enum ModelDiagnosisStatus
{
    /// <summary>No model endpoint is set.</summary>
    NotConfigured,

    /// <summary>A valid answer, which may be "unknown".</summary>
    Completed,

    Unavailable,
    TimedOut,

    /// <summary>The model answered, but not in a form that can be used or checked.</summary>
    Invalid,
}

/// <summary>What the language model concluded on its own. Advisory: it never creates or executes a recovery.</summary>
public sealed record ModelDiagnosis(
    ModelDiagnosisStatus Status,
    string? Model = null,
    string? Cause = null,
    string? Confidence = null,
    IReadOnlyList<string>? Evidence = null,
    string? SuggestedAction = null,
    string? Explanation = null,
    string? Note = null,
    double DurationMs = 0,
    int ToolCalls = 0,
    int? ContextLength = null,
    int? MaxPromptTokens = null)
{
    public const string UnknownCause = "unknown";
    public const string ManualInspection = "ManualInspection";

    public static IReadOnlyList<string> Causes { get; } = [.. FaultCatalog.Faults.Select(f => f.ExpectedRootCause), UnknownCause];

    public static IReadOnlyList<string> Actions { get; } = [.. Enum.GetNames<RecoveryAction>(), ManualInspection];

    public static IReadOnlyList<string> ConfidenceLevels { get; } = ["low", "medium", "high"];
}

/// <summary>Parses the model's final JSON and checks it against the data its tool calls returned.</summary>
public static class ModelDiagnosisParser
{
    private const int MaxEvidence = 6;
    private const int MaxText = 1200;

    public static ModelDiagnosis Parse(string? text, IReadOnlyList<ToolCallRecord> calls)
    {
        if (Extract(text) is not { } root)
        {
            return Invalid("The answer was not a JSON object.");
        }

        using (root)
        {
            var o = root.RootElement;
            var cause = Text(o, "cause");
            var action = Text(o, "suggestedAction");
            var confidence = Text(o, "confidence")?.ToLowerInvariant();
            if (cause is null || !ModelDiagnosis.Causes.Contains(cause))
            {
                return Invalid("The cause was missing or not one of the allowed values.");
            }

            if (action is null || !ModelDiagnosis.Actions.Contains(action))
            {
                return Invalid("The suggested action was missing or not one of the allowed values.");
            }

            if (confidence is null || !ModelDiagnosis.ConfidenceLevels.Contains(confidence))
            {
                return Invalid("The confidence was missing or not low, medium or high.");
            }

            var evidence = o.TryGetProperty("evidence", out var e) && e.ValueKind == JsonValueKind.Array
                ? e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => Clean(x.GetString()!)).Where(x => x.Length > 0).Take(MaxEvidence).ToList()
                : [];
            var notes = new List<string>();
            var checkedEvidence = evidence.Where(x => NarrativeValidator.IsSupportedByTools(x, calls)).ToList();
            if (checkedEvidence.Count < evidence.Count)
            {
                notes.Add($"{evidence.Count - checkedEvidence.Count} evidence item(s) removed: they contain numbers, alarm codes or claims that the tool results do not support.");
            }

            var known = cause != ModelDiagnosis.UnknownCause;
            if (known && checkedEvidence.Count == 0)
            {
                return Invalid("It named a cause without any evidence that could be checked against the tool results.");
            }

            if (!known && action != ModelDiagnosis.ManualInspection)
            {
                action = ModelDiagnosis.ManualInspection;
                notes.Add("The suggested fix was replaced by a manual inspection because the cause is unknown.");
            }

            var explanation = Clean(Text(o, "explanation") ?? string.Empty);
            if (explanation.Length > 0 && !NarrativeValidator.IsSupportedByTools(explanation, calls))
            {
                explanation = string.Empty;
                notes.Add("The explanation was removed: it contains numbers, alarm codes or claims that the tool results do not support.");
            }

            return new ModelDiagnosis(ModelDiagnosisStatus.Completed, Cause: cause, Confidence: confidence, Evidence: checkedEvidence, SuggestedAction: action, Explanation: explanation.Length > 0 ? explanation : null, Note: notes.Count > 0 ? string.Join(" ", notes) : null);
        }
    }

    private static ModelDiagnosis Invalid(string why) => new(ModelDiagnosisStatus.Invalid, Note: why);

    /// <summary>Accepts the object alone or inside a code fence / after a thinking block, but nothing that is not valid JSON.</summary>
    private static JsonDocument? Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var think = text.LastIndexOf("</think>", StringComparison.Ordinal);
        var body = think >= 0 ? text[(think + 8)..] : text;
        var start = body.IndexOf('{', StringComparison.Ordinal);
        var end = body.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(body[start..(end + 1)]);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()?.Trim() : null;

    private static string Clean(string s)
    {
        var printable = new string([.. s.Select(c => char.IsControl(c) ? ' ' : c)]).Trim();
        return printable.Length <= MaxText ? printable : printable[..MaxText];
    }
}

public enum DiagnosisComparison
{
    /// <summary>The model has not finished yet.</summary>
    Pending,
    Agree,
    Disagree,

    /// <summary>The model said "unknown".</summary>
    ModelUnsure,

    /// <summary>No usable model answer: the rules stand alone.</summary>
    RulesOnly,
}

public static class DiagnosisComparer
{
    public static DiagnosisComparison Compare(string? ruleCause, string? ruleAction, ModelDiagnosis? model)
    {
        if (model is null)
        {
            return DiagnosisComparison.Pending;
        }

        if (model.Status != ModelDiagnosisStatus.Completed)
        {
            return DiagnosisComparison.RulesOnly;
        }

        if (model.Cause == ModelDiagnosis.UnknownCause)
        {
            return DiagnosisComparison.ModelUnsure;
        }

        return model.Cause == ruleCause && model.SuggestedAction == ruleAction ? DiagnosisComparison.Agree : DiagnosisComparison.Disagree;
    }

    /// <summary>A person has to look: the two disagree, or the rules found no cause themselves.</summary>
    public static bool NeedsReview(DiagnosisComparison comparison, string? ruleCause) =>
        comparison == DiagnosisComparison.Disagree || ruleCause is null or DiagnosticRuleEngine.Undetermined or DiagnosticRuleEngine.NoFault;
}
