using System.ComponentModel;
using HandlerGuard.Core.Diagnostics;
using Microsoft.SemanticKernel;

namespace HandlerGuard.Infrastructure.Agent;

/// <summary>
/// The six tools the monitoring agent's model may call. Left out on purpose: <c>ProposeRecovery</c> (only the rules may
/// lead to a proposal) and <c>GenerateDiagnosticReport</c> (it would hand the model the rules' answer, so agreement between
/// the two would mean nothing).
/// </summary>
public sealed class ReadOnlyDiagnosticPlugin
{
    private readonly DiagnosticPlugin _inner;

    public ReadOnlyDiagnosticPlugin(DiagnosticToolbox tools)
    {
        _inner = new DiagnosticPlugin(tools);
    }

    [KernelFunction("GetMachineState")]
    [Description("Current machine state, component statuses, counters and held devices.")]
    public string GetMachineState() => _inner.GetMachineState();

    [KernelFunction("QueryTelemetry")]
    [Description("Statistics and trend of one metric. Metrics: vacuum_hold_kpa, motor_current_a, positioning_error_um, temperature_c, vision_response_ms, cycle_time_sec, pick_success_pct.")]
    public string QueryTelemetry(
        [Description("Metric key, e.g. temperature_c")] string metric,
        [Description("Window in seconds (5-300)")] double windowSeconds = 30) => _inner.QueryTelemetry(metric, windowSeconds);

    [KernelFunction("GetAlarmHistory")]
    [Description("Alarms of the current session, newest first.")]
    public string GetAlarmHistory(
        [Description("Maximum alarms to return")] int limit = 10,
        [Description("Only active alarms")] bool activeOnly = false) => _inner.GetAlarmHistory(limit, activeOnly);

    [KernelFunction("CompareWithBaseline")]
    [Description("Compares the recent value of one metric with its baseline and limits. Same metric keys as QueryTelemetry.")]
    public string CompareWithBaseline(
        [Description("Metric key, e.g. temperature_c")] string metric,
        [Description("Window in seconds (5-300)")] double windowSeconds = 20) => _inner.CompareWithBaseline(metric, windowSeconds);

    [KernelFunction("InspectComponent")]
    [Description("Status, alarms, related metrics, recent events and facts of one component: InputTray, PickArm, GantryAxis, PositioningStage, VisionCamera, TestSocket, SortGate, PassBin, FailBin.")]
    public string InspectComponent([Description("Component name")] string component) => _inner.InspectComponent(component);

    [KernelFunction("GetFaultHistory")]
    [Description("Earlier machine faults and recoveries.")]
    public string GetFaultHistory([Description("Maximum entries")] int limit = 5) => _inner.GetFaultHistory(limit);
}
