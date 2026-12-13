using System.Reflection;
using System.Text.Json;
using HandlerGuard.Core.Application;
using HandlerGuard.Core.Common;
using HandlerGuard.Core.Diagnostics;
using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;
using HandlerGuard.Infrastructure.Agent;
using HandlerGuard.Infrastructure.Services;
using static HandlerGuard.Tests.Diagnostics.DiagnosticTestKit;
using static HandlerGuard.Tests.Simulation.EngineTestHelpers;

namespace HandlerGuard.Tests.Diagnostics;

public class DiagnosticToolboxTests
{
    private static readonly JsonSerializerOptions Json = HandlerGuard.Infrastructure.Services.Json.Options;

    [Fact]
    public void GetMachineState_describes_the_machine_without_revealing_the_injected_fault()
    {
        var engine = Faulted(1, FaultType.VacuumLeak);
        var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)));

        var state = tools.GetMachineState();

        Assert.Equal("Faulted", state.State);
        Assert.True(state.FaultLatched);
        Assert.True(state.ActiveAlarmCount >= 2);
        Assert.Equal(9, state.Components.Count);
        Assert.Equal("Fault", state.Components.Single(c => c.Component == "PickArm").Status);
        Assert.InRange(state.AnalysisAnchorSimTime, 0, state.SimTime);
        Assert.NotNull(state.Counters);
    }

    [Theory]
    [InlineData(FaultType.VacuumLeak)]
    [InlineData(FaultType.AxisDrift)]
    [InlineData(FaultType.VisionTimeout)]
    public void No_tool_output_leaks_the_injected_scenario(FaultType type)
    {
        var engine = Faulted(1, type);
        var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)));

        tools.GenerateDiagnosticReport();
        tools.GetFaultHistory();
        foreach (var component in Enum.GetNames<ComponentId>())
        {
            tools.InspectComponent(component);
        }

        var everything = string.Join("\n", tools.Calls.Select(c => JsonSerializer.Serialize(c.Result, Json) + c.Summary + c.Arguments));
        Assert.DoesNotContain("injected", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("scenario", everything, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("recoveryFailsOnce", everything, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void QueryTelemetry_statistics_match_the_underlying_samples()
    {
        var (engine, data) = NewMachine(3, 60);
        var tools = Toolbox(data);

        var q = tools.QueryTelemetry("positioning_error_um", 30);

        var raw = engine.RecentTelemetry.Where(s => s.SimTime > engine.SimTime - 30).Select(s => s.PositioningErrorUm).ToList();
        Assert.Equal(raw.Count, q.SampleCount);
        Assert.Equal(Math.Round(raw.Average(), 3), q.Mean);
        Assert.Equal(Math.Round(raw.Min(), 3), q.Min);
        Assert.Equal(Math.Round(raw.Max(), 3), q.Max);
        Assert.Equal(Math.Round(raw[^1], 3), q.Last);
        Assert.InRange(q.Points.Count, 2, 15);
        Assert.Equal("µm", q.Unit);
        Assert.NotNull(q.SlopePerSec);
        Assert.InRange(Math.Abs(q.SlopePerSec.Value), 0, 0.2);
    }

    [Fact]
    public void QueryTelemetry_for_hold_vacuum_ignores_idle_samples_and_reports_a_falling_trend_during_a_leak()
    {
        var engine = Faulted(1, FaultType.VacuumLeak);
        var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)));

        var q = tools.QueryTelemetry("vacuum_hold_kpa", 30);

        Assert.True(q.SampleCount > 20);
        Assert.True(q.Min > 30, "hold samples are real vacuum levels, not the 0 kPa idle readings");
        Assert.True(q.SlopePerSec < -0.4);
        Assert.True(q.RecentMean < 45);
    }

    [Fact]
    public void Telemetry_queries_are_anchored_at_the_fault_time_so_evidence_does_not_age_out()
    {
        var engine = Faulted(1, FaultType.AxisDrift);
        var data = new EngineDiagnosticDataSource(new EngineAccessor(engine));
        var atFault = Toolbox(data).CompareWithBaseline("positioning_error_um").ObservedRecent;
        Run(engine, 120);

        var later = Toolbox(data).CompareWithBaseline("positioning_error_um").ObservedRecent;

        Assert.Equal(atFault, later);
        Assert.Equal("Fault", Toolbox(data).CompareWithBaseline("positioning_error_um").Status);
    }

    [Theory]
    [InlineData("nonsense")]
    [InlineData("")]
    [InlineData("vacuum; DROP TABLE")]
    public void Unknown_metrics_are_rejected_with_the_list_of_valid_ones(string metric)
    {
        var (_, data) = NewMachine(1, 5);
        var tools = Toolbox(data);

        var ex = Assert.Throws<ValidationException>(() => tools.QueryTelemetry(metric));

        Assert.Equal("unknown_metric", ex.Code);
        Assert.Contains("vacuum_hold_kpa", ex.Message);
        Assert.False(tools.Calls.Last().Success);
    }

    [Fact]
    public void Telemetry_window_is_clamped()
    {
        var (_, data) = NewMachine(1, 20);

        Assert.Equal(5, Toolbox(data).QueryTelemetry("temperature_c", -10).WindowSec);
        Assert.Equal(300, Toolbox(data).QueryTelemetry("temperature_c", 99999).WindowSec);
    }

    [Fact]
    public void CompareWithBaseline_is_normal_during_healthy_operation_and_flags_degradation()
    {
        var (engine, data) = NewMachine(2, 60);
        foreach (var metric in DiagnosticMetrics.All.Keys)
        {
            var c = Toolbox(data).CompareWithBaseline(metric);
            Assert.True(c.Status is "Normal", $"{metric} should be Normal but was {c.Status}: {c.Summary}");
            Assert.NotNull(c.ObservedRecent);
        }

        engine.InjectFault(FaultType.VisionTimeout);
        RunUntil(engine, e => e.State == MachineState.Faulted, 90);
        var vision = Toolbox(data).CompareWithBaseline("vision_response_ms");

        Assert.Equal("Fault", vision.Status);
        Assert.Equal(120, vision.Baseline);
        Assert.Equal(1000, vision.FaultThreshold);
        Assert.True(vision.DeviationPct > 500);
        Assert.Contains("→ Fault", vision.Summary);
    }

    [Fact]
    public void GetAlarmHistory_returns_newest_first_and_can_filter_active()
    {
        var engine = Faulted(1, FaultType.AxisDrift);
        var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)));

        var all = tools.GetAlarmHistory(20);
        var active = tools.GetAlarmHistory(20, true);

        Assert.Equal(all.Alarms.Select(a => a.RaisedAtSimTime).OrderByDescending(x => x), all.Alarms.Select(a => a.RaisedAtSimTime));
        Assert.Contains(all.Alarms, a => a.Code == FaultCatalog.AlarmAxisDrift && a.Severity == "Fault");
        Assert.All(active.Alarms, a => Assert.True(a.Active));
        Assert.Single(tools.GetAlarmHistory(1).Alarms);
    }

    [Fact]
    public void InspectComponent_returns_alarms_related_metrics_and_component_specific_facts()
    {
        var engine = Faulted(1, FaultType.VisionTimeout);
        var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)));

        var camera = tools.InspectComponent("VisionCamera");
        var arm = tools.InspectComponent("pickarm");

        Assert.Equal("Fault", camera.Status);
        Assert.Contains(camera.ActiveAlarms, a => a.Code == FaultCatalog.AlarmVisionTimeout);
        Assert.Contains(camera.RelatedMetrics, m => m.Metric == "vision_response_ms" && m.Status == "Fault");
        Assert.Equal("True", camera.Facts["haltedDuringInspection"]);
        Assert.StartsWith("D-", camera.Facts["deviceHeldAtStage"]);
        Assert.Equal("Normal", arm.Status);
        Assert.Empty(arm.ActiveAlarms);
        Assert.Equal("ValidationException", Record.Exception(() => tools.InspectComponent("Warp core"))?.GetType().Name);
    }

    [Fact]
    public void GetFaultHistory_lists_the_fault_and_a_later_recovery()
    {
        var engine = Faulted(1, FaultType.AxisDrift);
        var data = new EngineDiagnosticDataSource(new EngineAccessor(engine));
        Assert.Contains(Toolbox(data).GetFaultHistory().Entries, e => e.Kind == "MachineFaulted");
        engine.BeginRecovery(HandlerGuard.Core.Recovery.RecoveryPolicy.Authorize("1", RecoveryAction.RecalibrateAxis, "op", Epoch));
        RunUntil(engine, e => e.State == MachineState.Idle, 30);

        var history = Toolbox(data).GetFaultHistory();

        Assert.Contains(history.Entries, e => e.Kind == "RecoveryCompleted");
        Assert.Equal(history.Entries.Select(e => e.At).OrderByDescending(x => x), history.Entries.Select(e => e.At));
    }

    [Fact]
    public void GenerateDiagnosticReport_calls_the_underlying_tools_and_records_each_call()
    {
        var engine = Faulted(1, FaultType.VacuumLeak);
        var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)));
        var seen = new List<string>();
        tools.ToolCompleted += c => seen.Add(c.Name);

        var report = tools.GenerateDiagnosticReport();

        Assert.Equal(DiagnosticVerdict.FaultIdentified, report.Verdict);
        var names = tools.Calls.Select(c => c.Name).Distinct().ToList();
        foreach (var expected in new[] { "GetMachineState", "QueryTelemetry", "GetAlarmHistory", "CompareWithBaseline", "InspectComponent", "GetFaultHistory", "GenerateDiagnosticReport" })
        {
            Assert.Contains(expected, names);
        }

        Assert.Equal(tools.Calls.Select(c => c.Name), seen);
        Assert.Equal(Enumerable.Range(1, tools.Calls.Count), tools.Calls.Select(c => c.Index));
        Assert.All(tools.Calls, c => Assert.True(c.Success));
        Assert.Equal("GenerateDiagnosticReport", tools.Calls[^1].Name);
    }

    [Fact]
    public async Task ProposeRecovery_validates_the_action_and_only_creates_a_pending_proposal()
    {
        var engine = Faulted(1, FaultType.VacuumLeak);
        var proposer = new FakeProposer();
        var tools = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)), proposer);

        var result = await tools.ProposeRecoveryAsync("ReplaceVacuumCup", "leak");

        Assert.True(result.Created);
        Assert.True(result.RequiresOperatorApproval);
        Assert.Equal("Pending", result.Status);
        Assert.Single(proposer.Requests);
        Assert.Equal(MachineState.Faulted, engine.State);

        foreach (var bad in new[] { "FormatDisk", "OverrideSafetyInterlock", "", "1" })
        {
            var ex = await Assert.ThrowsAsync<ValidationException>(() => tools.ProposeRecoveryAsync(bad, "x"));
            Assert.Equal("action_not_allowed", ex.Code);
        }

        Assert.Single(proposer.Requests);
        var noProposer = Toolbox(new EngineDiagnosticDataSource(new EngineAccessor(engine)));
        Assert.Equal("proposer_unavailable", (await Assert.ThrowsAsync<ConflictException>(() => noProposer.ProposeRecoveryAsync("ReplaceVacuumCup", "x"))).Code);
    }

    [Fact]
    public void Diagnostic_tools_and_the_llm_plugin_have_no_way_to_control_the_machine()
    {
        var forbidden = new[] { typeof(IMachineController), typeof(SimulationEngine), typeof(HandlerGuard.Core.Recovery.RecoveryAuthorization) };
        foreach (var type in new[] { typeof(DiagnosticToolbox), typeof(DiagnosticPlugin), typeof(EngineDiagnosticDataSource), typeof(IDiagnosticDataSource), typeof(IRecoveryProposer) })
        {
            var members = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance).SelectMany(c => c.GetParameters().Select(p => p.ParameterType))
                .Concat(type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType)))
                .Concat(type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(p => p.PropertyType));
            Assert.DoesNotContain(members, t => forbidden.Contains(t));
        }

        // The only write-ish tool is ProposeRecovery, and it goes through IRecoveryProposer, whose contract only creates proposals.
        Assert.Equal(["ProposeAsync"], typeof(IRecoveryProposer).GetMethods().Select(m => m.Name));
        var plugin = typeof(DiagnosticPlugin).GetMethods().Where(m => m.GetCustomAttributes().Any(a => a.GetType().Name == "KernelFunctionAttribute")).Select(m => m.Name).OrderBy(x => x).ToList();
        Assert.Equal(["CompareWithBaseline", "GenerateDiagnosticReport", "GetAlarmHistory", "GetFaultHistory", "GetMachineState", "InspectComponent", "ProposeRecovery", "QueryTelemetry"], plugin);
    }

    private sealed class FakeProposer : IRecoveryProposer
    {
        public List<ProposeRecoveryRequest> Requests { get; } = [];

        public Task<RecoveryProposalResult> ProposeAsync(ProposeRecoveryRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(new RecoveryProposalResult(true, "1", request.Action.ToString(), "Pending", null, "pending", true));
        }
    }
}
