namespace HandlerGuard.Core.Diagnostics;

/// <summary>
/// Builds the deterministic explanation used when no LLM is available (or its text is rejected). It says why the evidence points to
/// the cause. The measurements, alarms, confidence and actions are listed next to it in the report, so it does not repeat them.
/// </summary>
public static class ReportNarrative
{
    public static string Compose(DiagnosticReport r)
    {
        if (r.Verdict is not (DiagnosticVerdict.FaultIdentified or DiagnosticVerdict.EarlyWarning))
        {
            return r.Verdict switch
            {
                DiagnosticVerdict.NoFaultDetected => "Every monitored reading is inside its normal range, so there is nothing to explain.",
                DiagnosticVerdict.InsufficientEvidence => "There is too little data to judge the machine yet.",
                _ => "The readings do not fit any known fault pattern, so no cause is named.",
            };
        }

        var parts = new List<string>
        {
            r.RootCauseKey switch
            {
                "vacuum_leak_pick_arm" => "The gripper is losing suction while it holds a device, which is how a leak at the cup or its line shows up.",
                "axis_positioning_drift" => "The axis no longer stops where it is told to, and the error keeps growing instead of staying constant, which is typical of drift.",
                "vision_inspection_timeout" => "The camera answers more and more slowly, so inspections stop finishing in time.",
                _ => "The readings match a known fault pattern.",
            },
        };

        var normal = r.Evidence.Where(e => e.Supports == "ruled_out" && e.Severity == "Info").Select(e => Subsystem(e.Metric)).OfType<string>().Distinct().ToList();
        if (normal.Count > 0)
        {
            parts.Add($"Other causes are unlikely: {Join(normal)} {(normal.Count == 1 ? "is" : "are")} normal.");
        }

        return string.Join(" ", parts);
    }

    private static string? Subsystem(string metric) => metric switch
    {
        DiagnosticMetrics.VacuumHold => "vacuum",
        DiagnosticMetrics.PositioningError => "positioning",
        DiagnosticMetrics.VisionResponse => "vision",
        DiagnosticMetrics.MotorCurrent => "motor current",
        _ => null,
    };

    private static string Join(List<string> items) =>
        items.Count == 1 ? items[0] : $"{string.Join(", ", items.Take(items.Count - 1))} and {items[^1]}";
}
