using System.Globalization;
using System.Text;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Infrastructure.Email;

namespace HandlerGuard.Infrastructure.Monitoring;

public enum IncidentEmailKind
{
    First,

    /// <summary>The first email reported a warning and the machine has stopped since.</summary>
    BecameFault,

    /// <summary>The model finished after the earlier emails and contradicts the rules.</summary>
    ModelDisagrees,
}

/// <summary>Plain-text incident mail. It contains no links: a recovery can only be approved in the application.</summary>
public static class IncidentEmail
{
    public static EmailMessage Compose(IncidentDto i, IncidentEmailKind kind)
    {
        var fault = i.Severity == "Fault";
        var what = i.Kind == "Backend" ? "Backend error" : fault ? "Machine fault" : "Early warning";
        var subject = kind switch
        {
            IncidentEmailKind.BecameFault => $"[HandlerGuard] Incident {i.Id} is now a machine fault",
            IncidentEmailKind.ModelDisagrees => $"[HandlerGuard] Incident {i.Id}: the language model disagrees with the rules",
            _ => $"[HandlerGuard] {what} (incident {i.Id})",
        };
        var b = new StringBuilder();
        b.AppendLine("HandlerGuard - SIMULATED test handler. No real machine is involved.").AppendLine();
        b.AppendLine(kind switch
        {
            IncidentEmailKind.BecameFault => "The early warning you were told about has become a fault: the machine has stopped.",
            IncidentEmailKind.ModelDisagrees => "The language model has finished and comes to a different conclusion than the rules you were told about.",
            _ => $"{what} detected.",
        });
        b.AppendLine(CultureInfo.InvariantCulture, $"Incident {i.Id}, opened {i.OpenedAt.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC, now {i.Status.ToLowerInvariant()}{(i.CloseReason is null ? string.Empty : $" ({i.CloseReason})")}.");
        if (i.NeedsReview)
        {
            b.AppendLine().AppendLine(i.Comparison == nameof(DiagnosisComparison.Disagree)
                ? "PLEASE CHECK: the rules and the language model disagree."
                : "PLEASE CHECK: the rules did not find a cause.");
        }

        Section(b, "What was noticed", i.Signals.Select(s => $"{s.Severity}: {s.Code}{(s.Component is null ? string.Empty : $" ({s.Component})")}{(s.Count > 1 ? $" x{s.Count}" : string.Empty)} - {s.Detail}"));

        b.AppendLine().AppendLine("Diagnosis by the rules");
        if (i.Rules is { } r)
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"  Problem: {r.Issue}");
            b.AppendLine(CultureInfo.InvariantCulture, $"  Cause: {r.CauseText} (rule score {r.Confidence:0.00})");
            Items(b, "Evidence", r.Evidence);
            Items(b, "Suggested fix", r.RecommendedActions);
        }
        else
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"  Not available: {i.RuleError}");
        }

        b.AppendLine().AppendLine("Diagnosis by the language model (advice only, it can be wrong)");
        if (i.Model is { Status: ModelDiagnosisStatus.Completed } m)
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"  Model: {m.Model}");
            b.AppendLine(CultureInfo.InvariantCulture, $"  Cause: {m.Cause} (its own confidence: {m.Confidence})");
            Items(b, "Evidence", m.Evidence ?? []);
            b.AppendLine(CultureInfo.InvariantCulture, $"  Suggested fix: {m.SuggestedAction}");
            if (m.Explanation is not null)
            {
                b.AppendLine(CultureInfo.InvariantCulture, $"  {m.Explanation}");
            }
        }
        else if (i.Model is null)
        {
            b.AppendLine("  Not finished yet. You get another email only if it disagrees with the rules; the app shows it either way.");
        }
        else
        {
            b.AppendLine(CultureInfo.InvariantCulture, $"  None: {i.Model.Note} The rules stand alone.");
        }

        b.AppendLine().AppendLine(i.ProposalId is null
            ? "No recovery is waiting for approval."
            : "A recovery proposal is waiting. Nothing runs until you approve it in the HandlerGuard application.");
        return new EmailMessage(subject, b.ToString());
    }

    private static void Section(StringBuilder b, string title, IEnumerable<string> lines)
    {
        b.AppendLine().AppendLine(title);
        foreach (var line in lines)
        {
            b.Append("  - ").AppendLine(line);
        }
    }

    private static void Items(StringBuilder b, string title, IReadOnlyList<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        b.Append("  ").Append(title).AppendLine(":");
        foreach (var line in lines)
        {
            b.Append("    - ").AppendLine(line);
        }
    }
}
