using System.Globalization;

namespace HandlerGuard.Core.Diagnostics;

/// <summary>Builds the deterministic, evidence-only explanation used when no LLM is available (or its text is rejected).</summary>
public static class ReportNarrative
{
    public static string Compose(DiagnosticReport r)
    {
        var parts = new List<string> { r.DetectedIssue };

        var supporting = r.Evidence.Where(e => e.Supports == "supports" && e.Metric != "alarms").Take(3).ToList();
        if (supporting.Count > 0)
        {
            parts.Add("Evidence: " + string.Join(" ", supporting.Select(e => Sentence(e.Observation))));
        }

        if (r.RelevantAlarms.Count > 0)
        {
            var codes = string.Join(", ", r.RelevantAlarms.Select(a => a.Code).Distinct());
            parts.Add($"Related alarms: {codes}.");
        }

        if (r.Verdict is DiagnosticVerdict.FaultIdentified or DiagnosticVerdict.EarlyWarning)
        {
            parts.Add($"Most likely cause: {Sentence(r.SuspectedRootCause)} Confidence {r.Confidence.ToString("P0", CultureInfo.InvariantCulture)} ({r.ConfidenceLevel}).");
            if (r.RecommendedActions.Count > 0)
            {
                parts.Add($"Recommended: {Sentence(r.RecommendedActions[0])}");
            }

            parts.Add(r.Verdict == DiagnosticVerdict.FaultIdentified
                ? "A simulated recovery can be proposed; it only runs after you approve it."
                : "No recovery can be proposed until the machine faults.");
        }
        else if (r.Limitations.Count > 0)
        {
            parts.Add(Sentence(r.Limitations[0]));
        }

        return string.Join(" ", parts);
    }

    private static string Sentence(string s)
    {
        s = s.Trim();
        return s.EndsWith('.') ? s : s + ".";
    }
}
