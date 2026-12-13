import { create } from 'zustand'
import { operatorName } from '../services/diagnosticsApi'
import type { AgentStep, DiagnosticsStatus, Investigation, RecoveryProposal } from '../types/diagnostics'

interface AgentStore {
  status: DiagnosticsStatus | null
  investigation: Investigation | null
  proposals: RecoveryProposal[]
  /** Bumped whenever persisted history may have changed, so the History tab refetches. */
  historyVersion: number
  /** Self-declared operator name; approving or rejecting a recovery needs one. */
  operator: string
  error: string | null

  setOperator: (name: string) => void
  setStatus: (s: DiagnosticsStatus) => void
  setInvestigation: (i: Investigation | null) => void
  pushStep: (investigationId: string, step: AgentStep) => void
  setProposals: (p: RecoveryProposal[]) => void
  upsertProposal: (p: RecoveryProposal) => void
  touchHistory: () => void
  setError: (message: string | null) => void
}

export const useAgentStore = create<AgentStore>((set) => ({
  status: null,
  investigation: null,
  proposals: [],
  historyVersion: 0,
  operator: operatorName.get(),
  error: null,

  setOperator: (name) => {
    operatorName.set(name.trim())
    set({ operator: name })
  },
  setStatus: (status) => set({ status }),
  setInvestigation: (investigation) =>
    set((s) => {
      // The HTTP response to "run" can arrive after the SignalR "reportReady" push for the same (very fast) run:
      // never let a stale Running view overwrite a finished one.
      const cur = s.investigation
      if (
        cur &&
        investigation &&
        cur.id === investigation.id &&
        cur.status !== 'Running' &&
        investigation.status === 'Running'
      )
        return s
      return { investigation }
    }),
  pushStep: (investigationId, step) =>
    set((s) => {
      const current = s.investigation
      // Progress for a run we have not seen yet starts a placeholder so tool activity is visible immediately.
      const base: Investigation =
        current && current.id === investigationId
          ? current
          : {
              id: investigationId,
              status: 'Running',
              startedAt: step.at,
              requestedBy: '',
              steps: [],
              report: null,
              proposal: null,
              error: null,
            }
      if (base.steps.some((x) => x.index === step.index)) return s
      return { investigation: { ...base, steps: [...base.steps, step].sort((a, b) => a.index - b.index) } }
    }),
  setProposals: (proposals) => set({ proposals }),
  upsertProposal: (p) =>
    set((s) => {
      const exists = s.proposals.some((x) => x.id === p.id)
      const proposals = exists ? s.proposals.map((x) => (x.id === p.id ? p : x)) : [p, ...s.proposals]
      return { proposals, historyVersion: s.historyVersion + 1 }
    }),
  touchHistory: () => set((s) => ({ historyVersion: s.historyVersion + 1 })),
  setError: (error) => set({ error }),
}))
