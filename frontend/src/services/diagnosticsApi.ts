import type {
  AuditEntry,
  DiagnosticsStatus,
  Investigation,
  RecoveryProposal,
  SessionDetail,
  SessionSummary,
} from '../types/diagnostics'
import { api } from './api'

const OPERATOR_KEY = 'handlerguard.operator'

/** The simulation has no authentication; the operator name is a self-declared label stored in the audit trail. */
export const operatorName = {
  get: (): string => {
    try {
      return localStorage.getItem(OPERATOR_KEY) || 'operator'
    } catch {
      return 'operator'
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
  run: () => api.post<Investigation>('/api/diagnostics/run', { operator: operatorName.get() }),
  /** Latest investigation, or undefined when none has run yet (204). */
  latest: () => api.get<Investigation | undefined>('/api/diagnostics/investigations/latest'),
  investigation: (id: string) => api.get<Investigation>(`/api/diagnostics/investigations/${id}`),
  proposals: (status?: string) =>
    api.get<RecoveryProposal[]>(`/api/recovery/proposals${status ? `?status=${status}` : ''}`),
  approve: (id: number, action: string) =>
    api.post<RecoveryProposal>(`/api/recovery/proposals/${id}/approve`, {
      action,
      operator: operatorName.get(),
    }),
  reject: (id: number, note: string) =>
    api.post<RecoveryProposal>(`/api/recovery/proposals/${id}/reject`, {
      note,
      operator: operatorName.get(),
    }),
  sessions: () => api.get<SessionSummary[]>('/api/history/sessions'),
  session: (id: number) => api.get<SessionDetail>(`/api/history/sessions/${id}`),
  audit: (sessionId?: number) =>
    api.get<AuditEntry[]>(`/api/history/audit?limit=200${sessionId ? `&sessionId=${sessionId}` : ''}`),
}
