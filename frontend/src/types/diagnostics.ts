/** Contracts mirrored from the backend (HandlerGuard.Core.Diagnostics / Infrastructure.Services). Enums are strings. */
import type { AlarmSeverity, ComponentId } from './machine'

export type DiagnosticVerdict =
  'NoFaultDetected' | 'EarlyWarning' | 'FaultIdentified' | 'Undetermined' | 'InsufficientEvidence'
export type ConfidenceLevel = 'Low' | 'Medium' | 'High'

export interface EvidenceItem {
  source: string
  metric: string
  observation: string
  value: number | null
  baseline: number | null
  severity: string
  supports: 'supports' | 'ruled_out' | 'context' | string
}

export interface AlarmView {
  id: number
  code: string
  severity: AlarmSeverity
  component: ComponentId
  message: string
  raisedAtSimTime: number
  active: boolean
}

export interface HypothesisScore {
  rootCauseKey: string
  name: string
  score: number
  maxScore: number
  qualified: boolean
}

export interface DiagnosticReport {
  generatedAt: string
  sessionNumber: number
  simTime: number
  verdict: DiagnosticVerdict
  detectedIssue: string
  rootCauseKey: string
  suspectedRootCause: string
  confidence: number
  confidenceLevel: ConfidenceLevel
  affectedComponent: ComponentId | null
  evidence: EvidenceItem[]
  relevantAlarms: AlarmView[]
  recommendedActions: string[]
  recommendedRecovery: string | null
  operationalImpact: string
  limitations: string[]
  hypotheses: HypothesisScore[]
  explanation: string
}

export interface AgentStep {
  index: number
  kind: 'info' | 'tool' | 'llm' | 'result' | string
  title: string
  detail: string
  status: 'ok' | 'error' | 'running' | string
  at: string
  durationMs: number | null
}

export interface StoredReport {
  id: number
  sessionId: number
  faultEventId: number | null
  createdAt: string
  mode: 'Deterministic' | 'LlmAssisted'
  narrativeSource: string
  narrativeNote: string | null
  llmModel: string | null
  report: DiagnosticReport
  steps: AgentStep[]
}

export interface ProposalResult {
  created: boolean
  proposalId: string | null
  action: string
  status: string
  rejectionCode: string | null
  message: string
  requiresOperatorApproval: boolean
}

export interface Investigation {
  id: string
  status: 'Running' | 'Completed' | 'Failed'
  startedAt: string
  requestedBy: string
  steps: AgentStep[]
  report: StoredReport | null
  proposal: ProposalResult | null
  error: string | null
}

export type ProposalStatus =
  'Pending' | 'Approved' | 'Executing' | 'Succeeded' | 'Failed' | 'Rejected' | 'Superseded' | 'Expired'

export interface RecoveryExecution {
  attempt: number
  startedAt: string
  completedAt: string | null
  success: boolean | null
  result: string | null
}

export interface RecoveryProposal {
  id: number
  sessionId: number
  faultEventId: number | null
  reportId: number | null
  action: string
  actionName: string
  description: string
  risk: string
  steps: string[]
  reason: string
  proposedBy: string
  status: ProposalStatus
  proposedAt: string
  decidedAt: string | null
  decidedBy: string | null
  decisionNote: string | null
  executions: RecoveryExecution[]
}

export interface DiagnosticsStatus {
  mode: 'Deterministic' | 'LlmAssisted'
  llmConfigured: boolean
  model: string | null
  tools: { name: string; description: string }[]
}

export interface SessionSummary {
  id: number
  startedAt: string
  endedAt: string | null
  endReason: string | null
  simDurationSec: number
  processed: number
  passed: number
  failed: number
  dropped: number
  pickFailures: number
  faultCount: number
  availabilityPct: number
  reportCount: number
  proposalCount: number
}

export interface ReportSummary {
  id: number
  createdAt: string
  mode: string
  verdict: DiagnosticVerdict
  rootCauseKey: string
  confidence: number
  detectedIssue: string
  narrativeSource: string
}

export interface FaultTrace {
  id: number
  scenario: string
  affectedComponent: string
  injectedAt: string
  faultedAt: string | null
  resolvedAt: string | null
  status: string
  resolution: string | null
  faultAlarmCodes: string | null
  reports: ReportSummary[]
  proposals: RecoveryProposal[]
}

export interface SessionDetail {
  session: SessionSummary
  faults: FaultTrace[]
  unlinkedReports: ReportSummary[]
}

export interface AuditEntry {
  id: number
  timestamp: string
  actor: string
  action: string
  entityType: string
  entityId: string | null
  sessionId: number | null
  details: string | null
}

export interface IncidentSignal {
  source: string
  code: string
  severity: 'Warning' | 'Fault'
  component: string | null
  detail: string
  count: number
}

export interface RuleDiagnosis {
  reportId: number
  verdict: string
  cause: string
  causeText: string
  confidence: number
  issue: string
  evidence: string[]
  suggestedAction: string | null
  recommendedActions: string[]
}

/** The language model's own conclusion. Advice only. */
export interface ModelDiagnosis {
  status: 'NotConfigured' | 'Completed' | 'Unavailable' | 'TimedOut' | 'Invalid'
  model: string | null
  cause: string | null
  confidence: string | null
  evidence: string[] | null
  suggestedAction: string | null
  explanation: string | null
  note: string | null
  durationMs: number
  toolCalls: number
  contextLength: number | null
}

export interface IncidentEmail {
  status: 'None' | 'Pending' | 'Sent' | 'Failed' | 'NotConfigured'
  at: string | null
  error: string | null
}

export interface Incident {
  id: number
  sessionId: number | null
  kind: 'Machine' | 'Backend'
  status: 'Open' | 'Closed'
  severity: 'Warning' | 'Fault'
  signals: IncidentSignal[]
  openedAt: string
  escalatedAt: string | null
  closedAt: string | null
  closeReason: string | null
  proposalId: number | null
  rules: RuleDiagnosis | null
  ruleError: string | null
  model: ModelDiagnosis | null
  comparison: 'Pending' | 'Agree' | 'Disagree' | 'ModelUnsure' | 'RulesOnly'
  needsReview: boolean
  email: IncidentEmail
  followUp: IncidentEmail
  disagreement: IncidentEmail
}

export interface MonitorStatus {
  enabled: boolean
  model: string | null
  minContextTokens: number
  emailConfigured: boolean
}
