import { useEffect, useState } from 'react'
import { diagnosticsApi } from '../services/diagnosticsApi'
import { useAgentStore } from '../store/agentStore'
import { useAppStore } from '../store/appStore'
import { useMachineStore } from '../store/machineStore'
import { AgentTimeline } from './AgentTimeline'
import { ProposalCard } from './ProposalCard'
import { ReportView } from './ReportView'

/** The diagnostic agent: run an investigation, watch its tool activity, review the report and decide on the proposal. */
export function DiagnosisPanel() {
  const view = useMachineStore((s) => s.view)
  const status = useAgentStore((s) => s.status)
  const investigation = useAgentStore((s) => s.investigation)
  const proposals = useAgentStore((s) => s.proposals)
  const setInvestigation = useAgentStore((s) => s.setInvestigation)
  const [error, setError] = useState<string | null>(null)
  const [starting, setStarting] = useState(false)
  const live = useAppStore((s) => s.connection === 'connected')
  const operator = useAgentStore((s) => s.operator)
  const setOperator = useAgentStore((s) => s.setOperator)

  const running = investigation?.status === 'Running'
  const stopped = !view || view.mode === 'Stopped'
  const proposalId = investigation?.proposal?.proposalId
  const linked = proposalId ? proposals.find((p) => String(p.id) === proposalId) : undefined
  const pending = proposals.filter((p) => p.status === 'Pending')
  // Show the investigation's own proposal, and any other proposal still waiting for a decision.
  const shown = [...(linked ? [linked] : []), ...pending.filter((p) => p.id !== linked?.id)]
  // Recent decisions of THIS machine session only: proposals stored from earlier sessions belong in the History tab and
  // must not masquerade as part of the current run.
  const lastSessionId = useAgentStore((s) => s.sessionId)
  const sessionId = investigation?.report?.sessionId ?? lastSessionId ?? linked?.sessionId ?? null
  const decided = proposals
    .filter((p) => !shown.some((x) => x.id === p.id))
    .filter((p) => (investigation ? sessionId === null || p.sessionId === sessionId : false))
    .slice(0, 6)

  // Safety net: if the SignalR push is missed (reconnect, race) poll the run until it finishes.
  const runningId = running ? investigation?.id : undefined
  useEffect(() => {
    if (!runningId) return
    const timer = setInterval(() => {
      diagnosticsApi
        .investigation(runningId)
        .then((i) => i.status !== 'Running' && setInvestigation(i))
        .catch(() => undefined)
    }, 1500)
    return () => clearInterval(timer)
  }, [runningId, setInvestigation])

  const run = async () => {
    setStarting(true)
    setError(null)
    try {
      setInvestigation(await diagnosticsApi.run(operator.trim()))
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not start the investigation')
    } finally {
      setStarting(false)
    }
  }

  const report = investigation?.report ?? null
  const recommended = report?.report.recommendedActions ?? []
  const executed = shown.filter((p) => p.status !== 'Pending')
  const awaiting = shown.filter((p) => p.status === 'Pending')
  const history = [...executed, ...decided]

  return (
    <div className="diagnosis" data-testid="diagnosis-panel">
      <div className="diag-bar">
        <button
          className="btn btn-primary"
          disabled={starting || running || stopped || !live}
          onClick={() => void run()}
          data-testid="run-diagnosis"
          title={stopped ? 'Start the simulation first' : 'Investigate the current machine condition'}
        >
          {running ? 'Investigating…' : 'Run diagnosis'}
        </button>
        <span
          className={`chip ${status?.llmConfigured ? 'chip-ok' : ''}`}
          data-testid="agent-mode"
          title={
            status?.model ? `Model ${status.model}` : 'No LLM configured: diagnosis uses deterministic rules'
          }
        >
          {status ? (status.llmConfigured ? 'LLM-assisted' : 'Deterministic') : '…'}
        </span>
        <span className="muted diag-hint">The agent reads data. It cannot change the machine.</span>
      </div>

      {error && (
        <p className="banner banner-error" role="alert" data-testid="diagnosis-error">
          {error}
        </p>
      )}

      {!investigation && !error && (
        <p className="empty" data-testid="diagnosis-empty">
          {stopped
            ? 'Start the simulation, then run a diagnosis when something looks wrong.'
            : 'No diagnosis yet. Run one to have the agent inspect telemetry, alarms and baselines.'}
        </p>
      )}

      {investigation?.status === 'Failed' && (
        <p className="banner banner-error" role="alert" data-testid="investigation-failed">
          Investigation failed: {investigation.error}
        </p>
      )}

      {investigation && (investigation.steps.length > 0 || running) && !report && (
        <>
          <h3>Agent activity</h3>
          <AgentTimeline steps={investigation.steps} running={running} />
        </>
      )}

      {report && (
        <section className="phase phase-diagnosis" data-testid="phase-diagnosis">
          <h3 className="phase-title">
            <b>1</b> Diagnosis <small>what the rules established from simulator data</small>
          </h3>
          <ReportView stored={report} showRecommendations={false} />
        </section>
      )}

      {(report || shown.length > 0) && (
        <section className="phase phase-recommendation" data-testid="phase-recommendation">
          <h3 className="phase-title">
            <b>2</b> Recommendation <small>proposed only, nothing has run</small>
          </h3>
          {recommended.length > 0 && (
            <ol className="actions" data-testid="recommended-actions">
              {recommended.map((a, i) => (
                <li key={i}>{a}</li>
              ))}
            </ol>
          )}
          <label className="op-name op-decision">
            <span>Operator</span>
            <input
              type="text"
              value={operator}
              maxLength={40}
              placeholder="your name (required to decide)"
              aria-label="Operator name"
              data-testid="operator-name"
              onChange={(e) => setOperator(e.target.value)}
            />
          </label>
          {awaiting.length === 0 ? (
            <p className="empty" data-testid="no-pending-proposal">
              No proposal is waiting for a decision.
            </p>
          ) : (
            awaiting.map((p) => <ProposalCard key={p.id} proposal={p} />)
          )}
          <p className="muted safe-note">
            The agent can only propose. Nothing runs until you approve it; the backend re-validates the action
            against its allowlist and the machine state.
          </p>
        </section>
      )}

      {(report || history.length > 0) && (
        <section className="phase phase-execution" data-testid="phase-execution">
          <h3 className="phase-title">
            <b>3</b> Execution <small>what the simulator actually did after a decision</small>
          </h3>
          {history.length === 0 ? (
            <p className="empty" data-testid="nothing-executed">
              Nothing has been executed.
            </p>
          ) : (
            history.map((p) => (
              <ProposalCard key={p.id} proposal={p} compact={decided.some((d) => d.id === p.id)} />
            ))
          )}
        </section>
      )}

      {investigation && (investigation.steps.length > 0 || running) && report && (
        <details className="phase phase-activity" open>
          <summary>Agent activity ({investigation.steps.length} steps)</summary>
          <AgentTimeline steps={investigation.steps} running={running} />
        </details>
      )}
    </div>
  )
}
