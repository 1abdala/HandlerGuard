import { useState } from 'react'
import { diagnosticsApi } from '../services/diagnosticsApi'
import { useAgentStore } from '../store/agentStore'
import { useAppStore } from '../store/appStore'
import type { RecoveryProposal } from '../types/diagnostics'

const STATUS_CLASS: Record<string, string> = {
  Pending: 'chip-warn',
  Approved: 'chip-warn',
  Executing: 'chip-warn',
  Succeeded: 'chip-ok',
  Failed: 'chip-fault',
  Rejected: '',
  Superseded: '',
  Expired: '',
}

const STATUS_TEXT: Record<string, string> = {
  Pending: 'Awaiting your decision',
  Approved: 'Approved',
  Executing: 'Executing in simulator…',
  Succeeded: 'Recovered',
  Failed: 'Recovery failed',
  Rejected: 'Rejected, not executed',
  Superseded: 'Superseded',
  Expired: 'Expired, not executed',
}

const STATUS_NOTE: Record<string, string> = {
  Rejected: 'No recovery was run. The machine stays as it was.',
  Superseded: 'A newer proposal replaced this one. It can no longer be approved.',
  Expired:
    'The fault this was proposed for has been resolved or the session ended. It can no longer be approved.',
}

/** One proposed recovery: explanation, steps, risk and — while pending — the approve/reject controls. */
export function ProposalCard({
  proposal,
  compact = false,
}: {
  proposal: RecoveryProposal
  compact?: boolean
}) {
  const upsert = useAgentStore((s) => s.upsertProposal)
  const operator = useAgentStore((s) => s.operator.trim())
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [note, setNote] = useState('')
  const pending = proposal.status === 'Pending'
  const live = useAppStore((s) => s.connection === 'connected')

  const decide = async (fn: () => Promise<RecoveryProposal>) => {
    setBusy(true)
    setError(null)
    try {
      upsert(await fn())
    } catch (e) {
      setError(e instanceof Error ? e.message : 'The request failed')
    } finally {
      setBusy(false)
    }
  }

  return (
    <section
      className={`proposal proposal-${proposal.status.toLowerCase()}`}
      data-testid="proposal-card"
      data-proposal-id={proposal.id}
      data-status={proposal.status}
    >
      <header className="proposal-head">
        <strong data-testid="proposal-action">{proposal.actionName}</strong>
        <span className={`chip ${STATUS_CLASS[proposal.status] ?? ''}`} data-testid="proposal-status">
          {STATUS_TEXT[proposal.status] ?? proposal.status}
        </span>
      </header>
      <p className="proposal-desc">{proposal.description}</p>
      {STATUS_NOTE[proposal.status] && (
        <p className="muted" data-testid="proposal-status-note">
          {STATUS_NOTE[proposal.status]}
        </p>
      )}
      {!compact && (
        <>
          <p className="muted">
            <b>Why:</b> {proposal.reason}
          </p>
          <ol className="proposal-steps" aria-label="Recovery sequence">
            {proposal.steps.map((s) => (
              <li key={s}>{s}</li>
            ))}
          </ol>
          <p className="muted">
            <b>Risk:</b> {proposal.risk}
          </p>
        </>
      )}
      {proposal.decidedBy && (
        <p className="muted" data-testid="proposal-decision">
          {proposal.status === 'Rejected' ? 'Rejected' : 'Approved'} by {proposal.decidedBy}
          {proposal.decisionNote ? ` — ${proposal.decisionNote}` : ''}
        </p>
      )}
      {proposal.executions.map((x) => (
        <p key={x.attempt} className={`muted exec ${x.success === false ? 'exec-fail' : ''}`}>
          Attempt {x.attempt}: {x.success === null ? 'running' : x.success ? 'succeeded' : 'failed'}
          {x.result ? ` — ${x.result}` : ''}
        </p>
      ))}
      {pending && (
        <div className="proposal-actions">
          <label className="note-field">
            <span className="muted">Reason (required to reject, recorded in the audit trail)</span>
            <input
              type="text"
              className="note-input"
              placeholder="e.g. a technician should inspect the suction cup first"
              aria-label="Decision note"
              value={note}
              maxLength={200}
              onChange={(e) => setNote(e.target.value)}
            />
          </label>
          {!operator && (
            <p className="muted" data-testid="operator-required">
              Enter your operator name above to approve or reject: decisions are recorded under it.
            </p>
          )}
          <button
            className="btn btn-ok"
            disabled={busy || !operator || !live}
            data-testid="approve-btn"
            onClick={() => void decide(() => diagnosticsApi.approve(proposal.id, proposal.action, operator))}
          >
            Approve &amp; execute
          </button>
          <button
            className="btn btn-danger"
            disabled={busy || !operator || !live || note.trim() === ''}
            title={note.trim() === '' ? 'Say why you are rejecting this proposal' : undefined}
            data-testid="reject-btn"
            onClick={() => void decide(() => diagnosticsApi.reject(proposal.id, note, operator))}
          >
            Reject
          </button>
        </div>
      )}
      {error && (
        <p className="banner banner-error" role="alert" data-testid="proposal-error">
          {error}
        </p>
      )}
    </section>
  )
}
