import type { AgentStep } from '../types/diagnostics'

const ICON: Record<string, string> = { tool: '⚙', llm: '✦', result: '✔', info: '•' }

/** Concise tool activity of an investigation: what was queried and what came back. Not model reasoning. */
export function AgentTimeline({ steps, running }: { steps: AgentStep[]; running: boolean }) {
  return (
    <ol className="timeline" data-testid="agent-timeline" aria-label="Investigation steps">
      {steps.map((s) => (
        <li
          key={s.index}
          className={`step step-${s.kind} ${s.status === 'error' ? 'step-error' : ''}`}
          data-testid="agent-step"
          data-kind={s.kind}
          data-status={s.status}
        >
          <span className="step-icon" aria-hidden>
            {s.status === 'error' ? '✖' : (ICON[s.kind] ?? '•')}
          </span>
          <div className="step-body">
            <div className="step-title">
              {s.title}
              {s.durationMs !== null && <span className="step-ms">{Math.round(s.durationMs)} ms</span>}
            </div>
            {s.detail && <div className="step-detail">{s.detail}</div>}
          </div>
        </li>
      ))}
      {running && (
        <li className="step step-running" data-testid="agent-running">
          <span className="step-icon spin" aria-hidden>
            ◌
          </span>
          <div className="step-body">
            <div className="step-title">Investigating…</div>
          </div>
        </li>
      )}
    </ol>
  )
}
