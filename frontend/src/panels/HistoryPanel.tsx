import { useEffect, useState } from 'react'
import { diagnosticsApi } from '../services/diagnosticsApi'
import { useAgentStore } from '../store/agentStore'
import type { AuditEntry, FaultTrace, SessionDetail, SessionSummary } from '../types/diagnostics'
import { ProposalCard } from './ProposalCard'

const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { hour12: false }) : '—')

function FaultBlock({ fault }: { fault: FaultTrace }) {
  return (
    <section className="trace" data-testid="history-fault" data-status={fault.status}>
      <header className="proposal-head">
        <strong>{fault.scenario}</strong>
        <span className={`chip ${fault.status === 'Resolved' ? 'chip-ok' : 'chip-warn'}`}>
          {fault.status}
        </span>
      </header>
      <p className="muted">
        Injected {when(fault.injectedAt)} · faulted {when(fault.faultedAt)} · resolved{' '}
        {when(fault.resolvedAt)}
        {fault.resolution ? ` (${fault.resolution})` : ''}
      </p>
      {fault.reports.map((r) => (
        <p key={r.id} className="trace-line" data-testid="history-report">
          📋 Report #{r.id}: {r.detectedIssue} — {Math.round(r.confidence * 100)}% · {r.mode}
        </p>
      ))}
      {fault.proposals.map((p) => (
        <ProposalCard key={p.id} proposal={p} compact />
      ))}
    </section>
  )
}

/** Past machine sessions with the traceable chain fault → diagnostic report → recovery proposal → result. */
export function HistoryPanel() {
  const version = useAgentStore((s) => s.historyVersion)
  const [sessions, setSessions] = useState<SessionSummary[] | null>(null)
  const [selected, setSelected] = useState<number | null>(null)
  const [detail, setDetail] = useState<SessionDetail | null>(null)
  const [audit, setAudit] = useState<AuditEntry[]>([])
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let live = true
    diagnosticsApi
      .sessions()
      .then((s) => {
        if (!live) return
        setSessions(s)
        setError(null)
        setSelected((cur) => cur ?? s[0]?.id ?? null)
      })
      .catch((e: Error) => live && setError(e.message))
    return () => {
      live = false
    }
  }, [version])

  useEffect(() => {
    if (selected === null) return
    let live = true
    Promise.all([diagnosticsApi.session(selected), diagnosticsApi.audit(selected)])
      .then(([d, a]) => {
        if (!live) return
        setDetail(d)
        setAudit(a)
      })
      .catch((e: Error) => live && setError(e.message))
    return () => {
      live = false
    }
  }, [selected, version])

  if (error)
    return (
      <p className="banner banner-error" role="alert" data-testid="history-error">
        {error}
      </p>
    )
  if (sessions === null) return <p className="empty">Loading history…</p>
  if (sessions.length === 0)
    return (
      <p className="empty" data-testid="history-empty">
        No sessions recorded yet. Start the simulation to create one.
      </p>
    )

  return (
    <div className="history" data-testid="history-panel">
      <h3>Sessions</h3>
      <ul className="sessions">
        {sessions.map((s) => (
          <li key={s.id}>
            <button
              className={`session-btn ${selected === s.id ? 'session-on' : ''}`}
              onClick={() => setSelected(s.id)}
              data-testid="session-row"
              data-session-id={s.id}
            >
              <span>
                <b>Session {s.id}</b> · {when(s.startedAt)}
              </span>
              <span className="muted">
                {s.endedAt ? `ended (${s.endReason})` : 'running'} · {s.processed} devices · {s.faultCount}{' '}
                fault
                {s.faultCount === 1 ? '' : 's'} · {s.reportCount} report{s.reportCount === 1 ? '' : 's'}
              </span>
            </button>
          </li>
        ))}
      </ul>

      {detail && (
        <>
          <h3>Faults and recoveries</h3>
          {detail.faults.length === 0 ? (
            <p className="empty">No faults in this session.</p>
          ) : (
            detail.faults.map((f) => <FaultBlock key={f.id} fault={f} />)
          )}
          {detail.unlinkedReports.length > 0 && (
            <>
              <h3>Other diagnostic reports</h3>
              {detail.unlinkedReports.map((r) => (
                <p key={r.id} className="trace-line">
                  📋 Report #{r.id}: {r.detectedIssue}
                </p>
              ))}
            </>
          )}
          <h3>Audit trail</h3>
          <ul className="audit" data-testid="audit-list">
            {audit.map((a) => (
              <li key={a.id}>
                <span className="muted">
                  {new Date(a.timestamp).toLocaleTimeString([], { hour12: false })}
                </span>{' '}
                <b>{a.action}</b> <span className="muted">by {a.actor}</span>
                {a.details ? <span className="muted"> — {a.details}</span> : null}
              </li>
            ))}
          </ul>
        </>
      )}
    </div>
  )
}
