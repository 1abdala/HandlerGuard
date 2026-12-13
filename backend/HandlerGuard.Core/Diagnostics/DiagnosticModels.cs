using HandlerGuard.Core.Faults;
using HandlerGuard.Core.Simulation;

namespace HandlerGuard.Core.Diagnostics;

/// <summary>Observable machine state as seen by diagnostic tools. Deliberately excludes the test bench's injected-fault ground truth.</summary>
public sealed record DiagnosticState(
    MachineState State,
    SimulationMode Mode,
    string Step,
    string StepId,
    double SimTime,
    DateTimeOffset Timestamp,
    int SessionNumber,
    IReadOnlyList<ComponentSnapshot> Components,
    IReadOnlyList<AlarmInfo> ActiveAlarms,
    CounterSnapshot Counters,
    RecoverySnapshot? Recovery,
    IReadOnlyList<DeviceSnapshot> Devices,
    TelemetrySample Telemetry);

public sealed record FaultHistoryEntry(
    DateTimeOffset At,
    int SessionNumber,
    string Kind,
    string? Component,
    string? Code,
    string Message,
    string? Resolution);

// ----- Tool results -----

public sealed record ComponentStatusInfo(string Component, string Status, string? Detail);

public sealed record MachineStateResult(
    string State,
    string Mode,
    string Step,
    double SimTime,
    DateTimeOffset Timestamp,
    int SessionNumber,
    int ActiveAlarmCount,
    bool FaultLatched,
    double AnalysisAnchorSimTime,
    IReadOnlyList<ComponentStatusInfo> Components,
    CounterSnapshot Counters,
    string? RecoveryStep,
    IReadOnlyList<string> HeldDevices);

public sealed record TelemetryPoint(double SimTime, double Value);

public sealed record TelemetryQueryResult(
    string Metric,
    string Unit,
    double WindowSec,
    double AnchorSimTime,
    int SampleCount,
    double? Min,
    double? Max,
    double? Mean,
    double? First,
    double? Last,
    double? RecentMean,
    double? SlopePerSec,
    IReadOnlyList<TelemetryPoint> Points,
    string? Note);

public sealed record AlarmView(
    int Id,
    string Code,
    string Severity,
    string Component,
    string Message,
    double RaisedAtSimTime,
    DateTimeOffset RaisedAt,
    bool Active,
    double? ClearedAtSimTime);

public sealed record AlarmHistoryResult(int Total, int ActiveCount, IReadOnlyList<AlarmView> Alarms);

public sealed record BaselineComparison(
    string Metric,
    string Unit,
    double Baseline,
    double? WarnThreshold,
    double? FaultThreshold,
    string Direction,
    double WindowSec,
    int SampleCount,
    double? ObservedMean,
    double? ObservedRecent,
    double? DeviationAbs,
    double? DeviationPct,
    double? SlopePerSec,
    string Status,
    string Summary);

public sealed record EventView(double SimTime, DateTimeOffset Timestamp, string Type, string Message, string? Component, string? Code);

public sealed record ComponentInspection(
    string Component,
    string Status,
    string? Detail,
    IReadOnlyList<AlarmView> ActiveAlarms,
    IReadOnlyList<BaselineComparison> RelatedMetrics,
    IReadOnlyList<EventView> RecentEvents,
    IReadOnlyDictionary<string, string> Facts);

public sealed record FaultHistoryResult(int Count, IReadOnlyList<FaultHistoryEntry> Entries);

// ----- Report -----

public enum DiagnosticVerdict
{
    NoFaultDetected,
    EarlyWarning,
    FaultIdentified,
    Undetermined,
    InsufficientEvidence,
}

public enum ConfidenceLevel
{
    Low,
    Medium,
    High,
}

public sealed record EvidenceItem(
    string Source,
    string Metric,
    string Observation,
    double? Value,
    double? Baseline,
    string Severity,
    string Supports);

public sealed record HypothesisScore(string RootCauseKey, string Name, double Score, double MaxScore, bool Qualified);

public sealed record DiagnosticReport(
    DateTimeOffset GeneratedAt,
    int SessionNumber,
    double SimTime,
    DiagnosticVerdict Verdict,
    string DetectedIssue,
    string RootCauseKey,
    string SuspectedRootCause,
    double Confidence,
    ConfidenceLevel ConfidenceLevel,
    ComponentId? AffectedComponent,
    IReadOnlyList<EvidenceItem> Evidence,
    IReadOnlyList<AlarmView> RelevantAlarms,
    IReadOnlyList<string> RecommendedActions,
    RecoveryAction? RecommendedRecovery,
    string OperationalImpact,
    IReadOnlyList<string> Limitations,
    IReadOnlyList<HypothesisScore> Hypotheses,
    string Explanation);

// ----- Recovery proposal hand-off -----

public sealed record ProposeRecoveryRequest(RecoveryAction Action, string Reason, string ProposedBy, string? ReportId);

public sealed record RecoveryProposalResult(
    bool Created,
    string? ProposalId,
    string Action,
    string Status,
    string? RejectionCode,
    string Message,
    bool RequiresOperatorApproval);

/// <summary>Creates a *pending* proposal for operator review. It cannot execute anything.</summary>
public interface IRecoveryProposer
{
    Task<RecoveryProposalResult> ProposeAsync(ProposeRecoveryRequest request, CancellationToken ct = default);
}

/// <summary>Read-only access to everything the diagnostic tools may look at.</summary>
public interface IDiagnosticDataSource
{
    SimulationOptions Options { get; }

    DiagnosticState GetState();

    /// <summary>Recent telemetry samples of the current session (oldest first).</summary>
    IReadOnlyList<TelemetrySample> GetTelemetry();

    /// <summary>All alarms of the current session (active and cleared).</summary>
    IReadOnlyList<AlarmInfo> GetAlarms();

    /// <summary>Machine events of the current session. Implementations must not leak bench (fault-injection) events.</summary>
    IReadOnlyList<MachineEvent> GetEvents();

    IReadOnlyList<FaultHistoryEntry> GetPriorFaults(int limit);
}
