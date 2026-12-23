namespace HandlerGuard.Infrastructure.Persistence;

public enum ProposalStatus
{
    Pending,
    Approved,
    Executing,
    Succeeded,
    Failed,
    Rejected,
    Superseded,
    Expired,
}

/// <summary>One continuous run of the simulated handler (Start → Reset/shutdown).</summary>
public class MachineSessionRecord
{
    public int Id { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    public string? EndReason { get; set; }

    public double SimDurationSec { get; set; }

    public int Processed { get; set; }

    public int Passed { get; set; }

    public int Failed { get; set; }

    public int Dropped { get; set; }

    public int PickFailures { get; set; }

    public int FaultCount { get; set; }

    public double AvailabilityPct { get; set; } = 100;

    public List<FaultEventRecord> Faults { get; set; } = [];
}

/// <summary>A fault scenario applied on the bench, from injection to resolution.</summary>
public class FaultEventRecord
{
    public int Id { get; set; }

    public int SessionId { get; set; }

    public MachineSessionRecord? Session { get; set; }

    /// <summary>Ground truth injected by the operator (never shown to the diagnostic agent).</summary>
    public string Scenario { get; set; } = string.Empty;

    public string AffectedComponent { get; set; } = string.Empty;

    public DateTimeOffset InjectedAt { get; set; }

    public DateTimeOffset? FaultedAt { get; set; }

    public DateTimeOffset? ResolvedAt { get; set; }

    public string Status { get; set; } = "Injected";

    public string? Resolution { get; set; }

    public bool RecoveryFailsOnce { get; set; }

    public string? FaultAlarmCodes { get; set; }
}

public class AlarmRecord
{
    public int Id { get; set; }

    public int SessionId { get; set; }

    public int? FaultEventId { get; set; }

    public int EngineAlarmId { get; set; }

    public string Code { get; set; } = string.Empty;

    public string Severity { get; set; } = string.Empty;

    public string Component { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public DateTimeOffset RaisedAt { get; set; }

    public DateTimeOffset? ClearedAt { get; set; }

    public string? ClearReason { get; set; }
}

/// <summary>Aggregated telemetry over a few seconds of simulated time (raw samples are not persisted).</summary>
public class TelemetrySummaryRecord
{
    public int Id { get; set; }

    public int SessionId { get; set; }

    public DateTimeOffset At { get; set; }

    public double FromSimTime { get; set; }

    public double ToSimTime { get; set; }

    public string State { get; set; } = string.Empty;

    public int SampleCount { get; set; }

    public double? VacuumHoldMean { get; set; }

    public double? VacuumHoldMin { get; set; }

    public double MotorCurrentMean { get; set; }

    public double MotorCurrentMax { get; set; }

    public double PositioningErrorMean { get; set; }

    public double PositioningErrorMax { get; set; }

    public double TemperatureMean { get; set; }

    public double VisionResponseMean { get; set; }

    public double VisionResponseMax { get; set; }

    public double CycleTimeSec { get; set; }

    public double PickSuccessPct { get; set; }

    public double AvailabilityPct { get; set; }
}

public class DiagnosticReportRecord
{
    public int Id { get; set; }

    public int SessionId { get; set; }

    public int? FaultEventId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>Deterministic or LlmAssisted.</summary>
    public string Mode { get; set; } = "Deterministic";

    /// <summary>Where the explanation text came from (deterministic, llm, or deterministic after the LLM text was rejected).</summary>
    public string NarrativeSource { get; set; } = "deterministic";

    public string? NarrativeNote { get; set; }

    public string? LlmModel { get; set; }

    public string Verdict { get; set; } = string.Empty;

    public string RootCauseKey { get; set; } = string.Empty;

    public double Confidence { get; set; }

    public string DetectedIssue { get; set; } = string.Empty;

    public string ReportJson { get; set; } = string.Empty;

    public string StepsJson { get; set; } = "[]";
}

public class RecoveryProposalRecord
{
    public int Id { get; set; }

    public int SessionId { get; set; }

    public int? FaultEventId { get; set; }

    public int? ReportId { get; set; }

    public string Action { get; set; } = string.Empty;

    public string Reason { get; set; } = string.Empty;

    public string ProposedBy { get; set; } = string.Empty;

    public ProposalStatus Status { get; set; } = ProposalStatus.Pending;

    public DateTimeOffset ProposedAt { get; set; }

    public DateTimeOffset? DecidedAt { get; set; }

    public string? DecidedBy { get; set; }

    public string? DecisionNote { get; set; }

    public int? SupersededById { get; set; }

    public List<RecoveryExecutionRecord> Executions { get; set; } = [];
}

public class RecoveryExecutionRecord
{
    public int Id { get; set; }

    public int ProposalId { get; set; }

    public RecoveryProposalRecord? Proposal { get; set; }

    public int Attempt { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public bool? Success { get; set; }

    public string? Result { get; set; }
}

public class AuditLogRecord
{
    public int Id { get; set; }

    public DateTimeOffset Timestamp { get; set; }

    public string Actor { get; set; } = string.Empty;

    public string Action { get; set; } = string.Empty;

    public string EntityType { get; set; } = string.Empty;

    public string? EntityId { get; set; }

    public int? SessionId { get; set; }

    public string? Details { get; set; }
}

public enum IncidentStatus
{
    Open,
    Closed,
}

public enum EmailStatus
{
    /// <summary>Not due yet, or not needed.</summary>
    None,
    Pending,
    Sent,
    Failed,

    /// <summary>Due, but email is not set up.</summary>
    NotConfigured,
}

/// <summary>Something abnormal the monitor found: what it saw, what the rules and the model concluded, and whether mail went out.</summary>
public class IncidentRecord
{
    public int Id { get; set; }

    /// <summary>Null for a backend error while no machine session was running.</summary>
    public int? SessionId { get; set; }

    /// <summary>"Machine" or "Backend".</summary>
    public string Kind { get; set; } = "Machine";

    public IncidentStatus Status { get; set; } = IncidentStatus.Open;

    public string Severity { get; set; } = "Warning";

    public string SignalsJson { get; set; } = "[]";

    public DateTimeOffset OpenedAt { get; set; }

    /// <summary>When a warning became a fault. Null if it started as a fault or never became one.</summary>
    public DateTimeOffset? EscalatedAt { get; set; }

    public DateTimeOffset? ClosedAt { get; set; }

    public string? CloseReason { get; set; }

    public int? ReportId { get; set; }

    public int? ProposalId { get; set; }

    /// <summary>Why the rules produced no report (null when they did).</summary>
    public string? RuleError { get; set; }

    /// <summary>Serialised ModelDiagnosis; null while the model is still working.</summary>
    public string? ModelJson { get; set; }

    public string Comparison { get; set; } = "Pending";

    public bool NeedsReview { get; set; }

    public EmailStatus Email { get; set; }

    public DateTimeOffset? EmailAt { get; set; }

    public string? EmailError { get; set; }

    public EmailStatus FollowUp { get; set; }

    public DateTimeOffset? FollowUpAt { get; set; }

    public string? FollowUpError { get; set; }

    /// <summary>The extra email sent when the model finishes after the earlier ones and disagrees with the rules.</summary>
    public EmailStatus Disagreement { get; set; }

    public DateTimeOffset? DisagreementAt { get; set; }

    public string? DisagreementError { get; set; }
}
