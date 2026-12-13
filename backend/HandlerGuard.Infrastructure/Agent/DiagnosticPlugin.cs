using System.ComponentModel;
using System.Text.Json;
using HandlerGuard.Core.Common;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Infrastructure.Services;
using Microsoft.SemanticKernel;

namespace HandlerGuard.Infrastructure.Agent;

/// <summary>
/// Semantic Kernel plugin exposing the diagnostic tools to the LLM. Every function is read-only; the only
/// state-changing one creates a *pending* proposal that an operator still has to approve.
/// </summary>
public sealed class DiagnosticPlugin
{
    private readonly DiagnosticToolbox _tools;

    public DiagnosticPlugin(DiagnosticToolbox tools)
    {
        _tools = tools;
    }

    [KernelFunction("GetMachineState")]
    [Description("Returns the current machine state, mode, active alarm count, component statuses, counters and held devices.")]
    public string GetMachineState() => Call(() => _tools.GetMachineState());

    [KernelFunction("QueryTelemetry")]
    [Description("Statistics and trend (min, max, mean, recent mean, slope per second, downsampled points) of one metric over a recent window. Metrics: vacuum_hold_kpa, motor_current_a, positioning_error_um, temperature_c, vision_response_ms, cycle_time_sec, pick_success_pct.")]
    public string QueryTelemetry(
        [Description("Metric key, e.g. vacuum_hold_kpa")] string metric,
        [Description("Window in seconds (5-300)")] double windowSeconds = 30) =>
        Call(() => _tools.QueryTelemetry(metric, windowSeconds));

    [KernelFunction("GetAlarmHistory")]
    [Description("Lists alarms of the current session (newest first) with severity, component, message and whether they are active.")]
    public string GetAlarmHistory(
        [Description("Maximum alarms to return")] int limit = 20,
        [Description("Only active alarms")] bool activeOnly = false) =>
        Call(() => _tools.GetAlarmHistory(limit, activeOnly));

    [KernelFunction("CompareWithBaseline")]
    [Description("Compares the recent value of a metric with its baseline and warning/fault thresholds and returns a status (Normal, Warning, Fault).")]
    public string CompareWithBaseline(
        [Description("Metric key, e.g. positioning_error_um")] string metric,
        [Description("Window in seconds (5-300)")] double windowSeconds = 20) =>
        Call(() => _tools.CompareWithBaseline(metric, windowSeconds));

    [KernelFunction("InspectComponent")]
    [Description("Detailed status of one component: active alarms, related metrics against baseline, recent events and facts. Components: InputTray, PickArm, GantryAxis, PositioningStage, VisionCamera, TestSocket, SortGate, PassBin, FailBin.")]
    public string InspectComponent([Description("Component name")] string component) => Call(() => _tools.InspectComponent(component));

    [KernelFunction("GetFaultHistory")]
    [Description("Earlier machine faults and recoveries (this and previous sessions).")]
    public string GetFaultHistory([Description("Maximum entries")] int limit = 10) => Call(() => _tools.GetFaultHistory(limit));

    [KernelFunction("GenerateDiagnosticReport")]
    [Description("Runs the deterministic root-cause analysis over all evidence and returns the structured diagnostic report (issue, root cause, confidence, evidence, recommended actions).")]
    public string GenerateDiagnosticReport() => Call(() => _tools.GenerateDiagnosticReport());

    [KernelFunction("ProposeRecovery")]
    [Description("Creates a PENDING recovery proposal for the operator. It does not execute anything; only an operator can approve it. Allowed actions: ReplaceVacuumCup, RecalibrateAxis, RestartVisionSystem.")]
    public async Task<string> ProposeRecovery(
        [Description("Allowlisted recovery action name")] string action,
        [Description("Short evidence-based reason")] string reason)
    {
        try
        {
            var result = await _tools.ProposeRecoveryAsync(action, reason).ConfigureAwait(false);
            return JsonSerializer.Serialize(result, Json.Options);
        }
        catch (DomainException ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message, code = ex.Code }, Json.Options);
        }
    }

    private static string Call<T>(Func<T> tool)
    {
        try
        {
            return JsonSerializer.Serialize(tool(), Json.Options);
        }
        catch (DomainException ex)
        {
            // Returned to the model as data so it can correct its arguments instead of aborting the conversation.
            return JsonSerializer.Serialize(new { error = ex.Message, code = ex.Code }, Json.Options);
        }
    }
}
