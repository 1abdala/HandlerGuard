using System.Globalization;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Diagnostics;

/// <summary>
/// Deterministic root-cause rules over the evidence gathered by the diagnostic tools. This is the foundation of every
/// diagnosis: it never uses ground truth (the injected fault), only observable telemetry, alarms and counters.
/// </summary>
public static class DiagnosticRuleEngine
{
    public const string NoFault = "none";
    public const string Undetermined = "undetermined";
    private const int MinSamplesForConclusion = 20;

    private sealed record Finding(string Name, double Weight, bool Met, EvidenceItem? Evidence, bool Primary = false);

    private sealed record Hypothesis(
        string Key,
        string Name,
        string Cause,
        ComponentId Component,
        RecoveryAction Action,
        IReadOnlyList<Finding> Findings,
        string PrimaryMetric,
        string[] Actions)
    {
        public double Score => Findings.Where(f => f.Met).Sum(f => f.Weight);

        public double Max => Findings.Sum(f => f.Weight);

        public bool PrimaryMet => Findings.Any(f => f.Primary && f.Met);

        public bool AlarmMet => Findings.Any(f => f.Name == "alarms" && f.Met);

        public bool Qualified => Score >= 5 && (PrimaryMet || AlarmMet) && Score / Max >= 0.4;
    }

    public static DiagnosticReport Analyze(EvidenceBundle b, SimulationOptions o, DateTimeOffset now)
    {
        var anchor = b.State.AnalysisAnchorSimTime;
        var recentAlarms = b.Alarms.Alarms.Where(a => a.RaisedAtSimTime > anchor - 60 || a.Active).ToList();
        var hypotheses = new[] { Vacuum(b, o, recentAlarms), Axis(b, o, recentAlarms), Vision(b, o, recentAlarms) };
        var qualified = hypotheses.Where(h => h.Qualified).OrderByDescending(h => h.Score / h.Max).ToList();
        var scores = hypotheses.Select(h => new HypothesisScore(h.Key, h.Name, h.Score, h.Max, h.Qualified)).ToList();
        var faulted = b.State.FaultLatched;
        var sampleCount = b.Telemetry.Values.Max(t => t.SampleCount);
        var limitations = new List<string>();

        if (qualified.Count == 0)
        {
            return NoMatch(b, o, now, scores, faulted, sampleCount, limitations);
        }

        var best = qualified[0];
        var normalized = best.Score / best.Max;
        var confidence = Math.Min(0.99, 0.35 + (0.65 * normalized));
        if (qualified.Count > 1 && qualified[1].Score / qualified[1].Max >= 0.5 * normalized)
        {
            confidence *= 0.7;
            limitations.Add($"Evidence also partly matches '{qualified[1].Name}' (score {qualified[1].Score:0}/{qualified[1].Max:0}); the diagnosis is less certain.");
        }

        if (sampleCount < MinSamplesForConclusion)
        {
            confidence = Math.Min(confidence, 0.5);
            limitations.Add($"Only {sampleCount} telemetry samples were available for the key metric, so the trend is weakly supported.");
        }

        confidence = Math.Round(confidence, 2);
        var level = confidence >= 0.8 ? ConfidenceLevel.High : confidence >= 0.55 ? ConfidenceLevel.Medium : ConfidenceLevel.Low;
        var evidence = best.Findings.Where(f => f.Met && f.Evidence is not null).Select(f => f.Evidence!).ToList();
        evidence.AddRange(RuledOut(b, o, best));

        var verdict = faulted ? DiagnosticVerdict.FaultIdentified : DiagnosticVerdict.EarlyWarning;
        var relevantCodes = RelevantCodes(best.Key);
        var relevantAlarms = recentAlarms.Where(a => relevantCodes.Contains(a.Code)).OrderBy(a => a.RaisedAtSimTime).ToList();
        var etaSeconds = EstimateSecondsToFaultLimit(best.PrimaryMetric, b);
        var issue = DetectedIssue(best, b, faulted);
        var impact = Impact(best, b, faulted, etaSeconds);
        if (!faulted)
        {
            limitations.Add("The machine has not faulted yet. A recovery can only be proposed once it is halted in the Faulted state.");
        }

        if (etaSeconds is { } eta)
        {
            evidence.Add(new EvidenceItem("CompareWithBaseline", best.PrimaryMetric, $"At the current trend the fault limit would be reached in about {eta:0} s.", Math.Round(eta, 0), null, "Info", "supports"));
        }

        var report = new DiagnosticReport(
            now,
            b.State.SessionNumber,
            b.State.SimTime,
            verdict,
            issue,
            best.Key,
            best.Cause,
            confidence,
            level,
            best.Component,
            evidence,
            relevantAlarms,
            best.Actions,
            best.Action,
            impact,
            limitations,
            scores,
            string.Empty);
        return report with { Explanation = ReportNarrative.Compose(report) };
    }

    // ----- no hypothesis qualified -----

    private static DiagnosticReport NoMatch(EvidenceBundle b, SimulationOptions o, DateTimeOffset now, List<HypothesisScore> scores, bool faulted, int sampleCount, List<string> limitations)
    {
        var activeFaultAlarms = b.Alarms.Alarms.Where(a => a.Active && a.Severity == "Fault").ToList();
        DiagnosticVerdict verdict;
        string issue;
        string cause;
        string key;
        double confidence;
        string impact;
        var actions = new List<string>();

        if (b.State.Mode == "Stopped" || sampleCount < MinSamplesForConclusion)
        {
            verdict = DiagnosticVerdict.InsufficientEvidence;
            key = Undetermined;
            issue = "Not enough telemetry to assess the machine.";
            cause = "Cannot be determined: the simulation has not produced enough data.";
            confidence = 0.2;
            impact = "None assessed.";
            limitations.Add($"Only {sampleCount} telemetry sample(s) available; at least {MinSamplesForConclusion} are needed. Start the simulation and let it run before diagnosing.");
            actions.Add("Start the simulation and collect more telemetry, then repeat the diagnosis.");
        }
        else if (faulted || activeFaultAlarms.Count > 0)
        {
            verdict = DiagnosticVerdict.Undetermined;
            key = Undetermined;
            var codes = string.Join(", ", activeFaultAlarms.Select(a => a.Code));
            issue = $"The machine is faulted ({(codes.Length > 0 ? codes : "no fault alarm")}) but the evidence does not match a known failure pattern.";
            cause = "Unknown: the telemetry does not match the vacuum-leak, axis-drift or vision-timeout signatures.";
            confidence = 0.3;
            impact = "Machine halted; production stopped until the cause is found.";
            limitations.Add("No automated recovery is proposed because no known pattern matched.");
            actions.Add("Inspect the faulted component manually using the active alarms.");
        }
        else
        {
            verdict = DiagnosticVerdict.NoFaultDetected;
            key = NoFault;
            issue = "No fault detected: monitored metrics are within baseline and no fault alarms are active.";
            cause = "None: the machine is operating normally.";
            confidence = 0.9;
            impact = "None. Production is running normally.";
            actions.Add("No action required. Continue monitoring.");
        }

        var evidence = new List<EvidenceItem>();
        foreach (var (metric, c) in b.Comparisons.Where(kv => kv.Value.Status != "NoData"))
        {
            evidence.Add(new EvidenceItem("CompareWithBaseline", metric, c.Summary, c.ObservedRecent, c.Baseline, c.Status == "Normal" ? "Info" : c.Status, "ruled_out"));
        }

        var report = new DiagnosticReport(now, b.State.SessionNumber, b.State.SimTime, verdict, issue, key, cause, confidence, confidence >= 0.8 ? ConfidenceLevel.High : confidence >= 0.55 ? ConfidenceLevel.Medium : ConfidenceLevel.Low, null, evidence, b.Alarms.Alarms.Where(a => a.Active).ToList(), actions, null, impact, limitations, scores, string.Empty);
        _ = o;
        return report with { Explanation = ReportNarrative.Compose(report) };
    }

    // ----- hypotheses -----

    private static Hypothesis Vacuum(EvidenceBundle b, SimulationOptions o, List<AlarmView> alarms)
    {
        var cmp = b.Comparisons[DiagnosticMetrics.VacuumHold];
        var q = b.Telemetry[DiagnosticMetrics.VacuumHold];
        var pick = b.Comparisons[DiagnosticMetrics.PickSuccess];
        var codes = new[] { FaultCatalog.AlarmVacLow, FaultCatalog.AlarmPickFail, FaultCatalog.AlarmVacLeak, FaultCatalog.AlarmPickFailRepeat };
        var matched = alarms.Where(a => codes.Contains(a.Code)).Select(a => a.Code).Distinct().ToList();
        var degraded = cmp.Status is "Warning" or "Fault";
        var counters = b.State.Counters;
        var failures = counters.PickFailures;
        var findings = new List<Finding>
        {
            new("hold_vacuum_low", 3, degraded, degraded ? Ev("CompareWithBaseline", DiagnosticMetrics.VacuumHold, cmp.Summary, cmp.ObservedRecent, cmp.Baseline, cmp.Status) : null, Primary: true),
            new("hold_vacuum_fault_level", 1, cmp.Status == "Fault", cmp.Status == "Fault" ? Ev("CompareWithBaseline", DiagnosticMetrics.VacuumHold, $"Hold vacuum is below the fault limit of {o.VacuumFaultKpa:0} kPa.", cmp.ObservedRecent, o.VacuumFaultKpa, "Fault") : null),
            new("hold_vacuum_falling", 2, q.SlopePerSec is < -0.4 && q.SampleCount >= 5, Ev("QueryTelemetry", DiagnosticMetrics.VacuumHold, $"Hold vacuum is falling at {q.SlopePerSec:0.00} kPa/s over the last {q.WindowSec:0} s ({q.SampleCount} samples).", q.SlopePerSec, null, "Warning")),
            new("pick_failures", 2, failures >= 2 || pick.Status is "Warning" or "Fault", Ev("GetMachineState", DiagnosticMetrics.PickSuccess, $"{failures} pick failure(s) recorded this session; rolling pick success rate {pick.ObservedRecent?.ToString("0", CultureInfo.InvariantCulture) ?? "n/a"} %.", failures, null, "Warning")),
            new("alarms", 2, matched.Count > 0, Ev("GetAlarmHistory", "alarms", $"Related alarms raised: {string.Join(", ", matched)}.", matched.Count, null, "Warning")),
            new("device_dropped", 1, counters.Dropped >= 1 || alarms.Any(a => a.Code == FaultCatalog.AlarmDeviceDropped), Ev("GetMachineState", "devices_dropped", $"{counters.Dropped} device(s) dropped in transit (device handling error).", counters.Dropped, null, "Warning")),
        };
        return new Hypothesis(
            FaultCatalog.Get(FaultType.VacuumLeak).ExpectedRootCause,
            "Vacuum leak at the pick-and-place arm",
            "Vacuum leak at the pick-and-place arm: a worn or cracked suction cup, or a leaking vacuum line, cannot hold vacuum.",
            ComponentId.PickArm,
            RecoveryAction.ReplaceVacuumCup,
            findings,
            DiagnosticMetrics.VacuumHold,
            [
                "Inspect the suction cup and vacuum line for cracks, wear or loose fittings.",
                "Replace the vacuum cup (simulated recovery: Replace vacuum cup).",
                $"Leak-test and confirm hold vacuum returns to about {o.VacuumHoldKpa:0} kPa before resuming production.",
            ]);
    }

    private static Hypothesis Axis(EvidenceBundle b, SimulationOptions o, List<AlarmView> alarms)
    {
        var pos = b.Comparisons[DiagnosticMetrics.PositioningError];
        var q = b.Telemetry[DiagnosticMetrics.PositioningError];
        var cur = b.Comparisons[DiagnosticMetrics.MotorCurrent];
        var cyc = b.Comparisons[DiagnosticMetrics.CycleTime];
        var codes = new[] { FaultCatalog.AlarmPosWarn, FaultCatalog.AlarmAxisDrift, FaultCatalog.AlarmMotorHigh, FaultCatalog.AlarmCycleTimeHigh, FaultCatalog.AlarmTempHigh };
        var matched = alarms.Where(a => codes.Contains(a.Code)).Select(a => a.Code).Distinct().ToList();
        var degraded = pos.Status is "Warning" or "Fault";
        var currentHigh = cur.Status is "Warning" or "Fault" || (cur.ObservedRecent is { } c && c > o.MotorTypicalA * 1.25 && cur.SampleCount >= 5 && b.Telemetry[DiagnosticMetrics.MotorCurrent].SlopePerSec is > 0.01);
        var cycleHigh = cyc.Status is "Warning" or "Fault" || (cyc.ObservedRecent is { } t && t > o.CycleTimeBaselineSec * 1.05);
        var findings = new List<Finding>
        {
            new("positioning_error_high", 3, degraded, degraded ? Ev("CompareWithBaseline", DiagnosticMetrics.PositioningError, pos.Summary, pos.ObservedRecent, pos.Baseline, pos.Status) : null, Primary: true),
            new("positioning_error_fault_level", 1, pos.Status == "Fault", pos.Status == "Fault" ? Ev("CompareWithBaseline", DiagnosticMetrics.PositioningError, $"Positioning error is beyond the fault limit of {o.PositioningFaultUm:0} µm.", pos.ObservedRecent, o.PositioningFaultUm, "Fault") : null),
            new("positioning_error_rising", 2, q.SlopePerSec is > 0.3 && q.SampleCount >= 5, Ev("QueryTelemetry", DiagnosticMetrics.PositioningError, $"Positioning error is rising at {q.SlopePerSec:0.00} µm/s over the last {q.WindowSec:0} s ({q.SampleCount} samples).", q.SlopePerSec, null, "Warning")),
            new("motor_current_high", 2, currentHigh, Ev("CompareWithBaseline", DiagnosticMetrics.MotorCurrent, cur.Summary, cur.ObservedRecent, cur.Baseline, cur.Status == "Normal" ? "Warning" : cur.Status)),
            new("cycle_time_long", 1, cycleHigh, Ev("CompareWithBaseline", DiagnosticMetrics.CycleTime, cyc.Summary, cyc.ObservedRecent, cyc.Baseline, cyc.Status == "Normal" ? "Warning" : cyc.Status)),
            new("alarms", 2, matched.Count > 0, Ev("GetAlarmHistory", "alarms", $"Related alarms raised: {string.Join(", ", matched)}.", matched.Count, null, "Warning")),
        };
        return new Hypothesis(
            FaultCatalog.Get(FaultType.AxisDrift).ExpectedRootCause,
            "Axis positioning drift",
            "Gantry axis positioning drift: the axis calibration/encoder has drifted, so placement error grows and the motor works harder.",
            ComponentId.PositioningStage,
            RecoveryAction.RecalibrateAxis,
            findings,
            DiagnosticMetrics.PositioningError,
            [
                "Inspect the gantry rail, encoder scale and coupling for contamination, looseness or wear.",
                "Re-home and recalibrate the axis (simulated recovery: Recalibrate axis).",
                $"Verify positioning error returns below {o.PositioningWarnUm:0} µm (baseline about {o.PositioningErrorUm:0} µm) before resuming.",
            ]);
    }

    private static Hypothesis Vision(EvidenceBundle b, SimulationOptions o, List<AlarmView> alarms)
    {
        var vis = b.Comparisons[DiagnosticMetrics.VisionResponse];
        var q = b.Telemetry[DiagnosticMetrics.VisionResponse];
        var codes = new[] { FaultCatalog.AlarmVisionSlow, FaultCatalog.AlarmVisionTimeout };
        var matched = alarms.Where(a => codes.Contains(a.Code)).Select(a => a.Code).Distinct().ToList();
        var degraded = vis.Status is "Warning" or "Fault";
        var camera = b.Inspections.FirstOrDefault(i => i.Component == nameof(ComponentId.VisionCamera));
        var held = camera is not null && camera.Facts.TryGetValue("deviceHeldAtStage", out var h) && h != "none";
        var halted = camera is not null && camera.Facts.TryGetValue("haltedDuringInspection", out var hd) && hd == bool.TrueString;
        var findings = new List<Finding>
        {
            new("vision_latency_high", 3, degraded, degraded ? Ev("CompareWithBaseline", DiagnosticMetrics.VisionResponse, vis.Summary, vis.ObservedRecent, vis.Baseline, vis.Status) : null, Primary: true),
            new("vision_beyond_timeout", 1, vis.Status == "Fault", vis.Status == "Fault" ? Ev("CompareWithBaseline", DiagnosticMetrics.VisionResponse, $"Vision response exceeds the {o.VisionTimeoutMs:0} ms inspection timeout.", vis.ObservedRecent, o.VisionTimeoutMs, "Fault") : null),
            new("vision_latency_rising", 2, q.SlopePerSec is > 20 && q.SampleCount >= 5, Ev("QueryTelemetry", DiagnosticMetrics.VisionResponse, $"Vision response time is rising at {q.SlopePerSec:0} ms/s over the last {q.WindowSec:0} s ({q.SampleCount} samples).", q.SlopePerSec, null, "Warning")),
            new("alarms", 2, matched.Count > 0, Ev("GetAlarmHistory", "alarms", $"Related alarms raised: {string.Join(", ", matched)}.", matched.Count, null, "Warning")),
            new("processing_interrupted", 2, held || halted, Ev("InspectComponent", "VisionCamera", held ? $"A device is held at the positioning stage ({camera!.Facts["deviceHeldAtStage"]}) and processing stopped during inspection." : "Machine halted while aligning and inspecting a device.", null, null, "Fault")),
        };
        return new Hypothesis(
            FaultCatalog.Get(FaultType.VisionTimeout).ExpectedRootCause,
            "Vision inspection timeout",
            "Vision system degradation: the camera/controller response time keeps growing until an inspection request times out.",
            ComponentId.VisionCamera,
            RecoveryAction.RestartVisionSystem,
            findings,
            DiagnosticMetrics.VisionResponse,
            [
                "Check the camera link, controller load and lighting controller for communication errors.",
                "Restart the vision system (simulated recovery: Restart vision system).",
                $"Confirm the response time returns to about {o.VisionResponseMs:0} ms; the device held at the stage is removed during recovery.",
            ]);
    }

    // ----- text helpers -----

    private static EvidenceItem Ev(string source, string metric, string observation, double? value, double? baseline, string severity) =>
        new(source, metric, observation, value is null ? null : Math.Round(value.Value, 3), baseline, severity == "Normal" ? "Info" : severity, "supports");

    private static IEnumerable<EvidenceItem> RuledOut(EvidenceBundle b, SimulationOptions o, Hypothesis best)
    {
        _ = o;
        foreach (var (metric, c) in b.Comparisons)
        {
            if (DiagnosticMetrics.All[metric].Component == best.Component || c.Status != "Normal" || c.ObservedRecent is null)
            {
                continue;
            }

            if (metric is DiagnosticMetrics.Temperature or DiagnosticMetrics.CycleTime)
            {
                continue;
            }

            yield return new EvidenceItem("CompareWithBaseline", metric, $"{c.Summary}", c.ObservedRecent, c.Baseline, "Info", "ruled_out");
        }
    }

    private static string[] RelevantCodes(string key) => key switch
    {
        "vacuum_leak_pick_arm" => [FaultCatalog.AlarmVacLow, FaultCatalog.AlarmPickFail, FaultCatalog.AlarmVacLeak, FaultCatalog.AlarmPickFailRepeat, FaultCatalog.AlarmDeviceDropped],
        "axis_positioning_drift" => [FaultCatalog.AlarmPosWarn, FaultCatalog.AlarmAxisDrift, FaultCatalog.AlarmMotorHigh, FaultCatalog.AlarmCycleTimeHigh, FaultCatalog.AlarmTempHigh],
        "vision_inspection_timeout" => [FaultCatalog.AlarmVisionSlow, FaultCatalog.AlarmVisionTimeout],
        _ => [],
    };

    private static double? EstimateSecondsToFaultLimit(string metric, EvidenceBundle b)
    {
        var c = b.Comparisons[metric];
        var slope = b.Telemetry[metric].SlopePerSec;
        if (c.Status == "Fault" || c.FaultThreshold is not { } limit || c.ObservedRecent is not { } recent || slope is null || Math.Abs(slope.Value) < 1e-6)
        {
            return null;
        }

        var eta = (limit - recent) / slope.Value;
        return eta is > 0 and < 600 ? eta : null;
    }

    private static string DetectedIssue(Hypothesis h, EvidenceBundle b, bool faulted)
    {
        var c = b.Comparisons[h.PrimaryMetric];
        var recent = c.ObservedRecent?.ToString("0.#", CultureInfo.InvariantCulture) ?? "n/a";
        var prefix = faulted ? "Machine faulted" : "Early warning";
        return h.Key switch
        {
            "vacuum_leak_pick_arm" => $"{prefix}: pick-and-place arm cannot hold vacuum (hold vacuum {recent} kPa vs {c.Baseline:0} kPa baseline){(b.State.Counters.PickFailures > 0 ? $" with {b.State.Counters.PickFailures} pick failure(s)" : string.Empty)}.",
            "axis_positioning_drift" => $"{prefix}: positioning error {recent} µm vs {c.Baseline:0} µm baseline and rising, motor current elevated.",
            "vision_inspection_timeout" => $"{prefix}: vision response {recent} ms vs {c.Baseline:0} ms baseline; inspection {(faulted ? "timed out" : "is degrading toward timeout")}.",
            _ => prefix,
        };
    }

    private static string Impact(Hypothesis h, EvidenceBundle b, bool faulted, double? eta)
    {
        var processed = b.State.Counters.Processed;
        if (faulted)
        {
            var held = b.State.HeldDevices.Count > 0 ? $" Device(s) {string.Join(", ", b.State.HeldDevices)} are held in the machine and will be purged during recovery." : string.Empty;
            return $"Machine is halted ({b.State.State}); production is stopped until recovery completes. {processed} device(s) processed this session; availability reduced while faulted.{held}";
        }

        var soon = eta is { } e ? $" At the current trend the fault limit is reached in about {e:0} s." : string.Empty;
        return h.Key switch
        {
            "vacuum_leak_pick_arm" => $"Machine still running, but continued operation risks more pick failures and dropped devices.{soon}",
            "axis_positioning_drift" => $"Machine still running; placement accuracy is degrading and cycle time is lengthening.{soon}",
            _ => $"Machine still running; the next inspection may time out and halt processing.{soon}",
        };
    }
}
