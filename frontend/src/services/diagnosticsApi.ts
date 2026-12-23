import type {
  AuditEntry,
  DiagnosticsStatus,
  Incident,
  Investigation,
  MonitorStatus,
  RecoveryProposal,
  SessionDetail,
  SessionSummary,
} from '../types/diagnostics'
import { api } from './api'

const OPERATOR_KEY = 'handlerguard.operator'

/**
 * The simulation has no authentication; the operator name is a self-declared label stored in the audit trail.
 * It starts empty on purpose: approving a recovery must be attributable to a name the operator typed, not a default.
 */
export const operatorName = {
  get: (): string => {
    try {
      return localStorage.getItem(OPERATOR_KEY) ?? ''
    } catch {
      return ''
    }
  },
  set: (name: string) => {
    try {
      localStorage.setItem(OPERATOR_KEY, name)
    } catch {
      // Storage unavailable (private mode): the name only applies to this page load.
    }
  },
}

export const diagnosticsApi = {
  status: () => api.get<DiagnosticsStatus>('/api/diagnostics/status'),
  run: (operator?: string) =>
    api.post<Investigation>('/api/diagnostics/run', { operator: operator || undefined }),
  /** Latest investigation, or undefined when none has run yet (204). */
  latest: () => api.get<Investigation | undefined>('/api/diagnostics/investigations/latest'),
  investigation: (id: string) => api.get<Investigation>(`/api/diagnostics/investigations/${id}`),
  incidents: () => api.get<Incident[]>('/api/incidents'),
  monitorStatus: () => api.get<MonitorStatus>('/api/incidents/status'),
  proposals: (status?: string) =>
    api.get<RecoveryProposal[]>(`/api/recovery/proposals${status ? `?status=${status}` : ''}`),
  approve: (id: number, action: string, operator: string) =>
    api.post<RecoveryProposal>(`/api/recovery/proposals/${id}/approve`, { action, operator }),
  reject: (id: number, note: string, operator: string) =>
    api.post<RecoveryProposal>(`/api/recovery/proposals/${id}/reject`, { note, operator }),
  sessions: () => api.get<SessionSummary[]>('/api/history/sessions'),
  session: (id: number) => api.get<SessionDetail>(`/api/history/sessions/${id}`),
  audit: (sessionId?: number) =>
    api.get<AuditEntry[]>(`/api/history/audit?limit=200${sessionId ? `&sessionId=${sessionId}` : ''}`),
}
