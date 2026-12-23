import { useIncidentStore } from '../store/incidentStore'
import type { Incident, IncidentEmail, ModelDiagnosis, RuleDiagnosis } from '../types/diagnostics'

const time = (iso: string) => new Date(iso).toLocaleString([], { hour12: false })

const CAUSE: Record<string, string> = {
  vacuum_leak_pick_arm: 'Vacuum leak at the pick arm',
  axis_positioning_drift: 'Axis positioning drift',
  vision_inspection_timeout: 'Vision inspection timeout',
  unknown: 'Unknown',
  undetermined: 'Undetermined',
  none: 'No fault found',
}
const ACTION: Record<string, string> = {
  ReplaceVacuumCup: 'Replace vacuum cup',
  RecalibrateAxis: 'Recalibrate axis',
  RestartVisionSystem: 'Restart vision system',
  ManualInspection: 'Inspect by hand',
}
const COMPARISON: Record<Incident['comparison'], { text: string; chip: string }> = {
  Pending: { text: 'Model working…', chip: '' },
  Agree: { text: 'Both agree', chip: 'chip-ok' },
  Disagree: { text: 'They disagree', chip: 'chip-fault' },
  ModelUnsure: { text: 'Model unsure', chip: 'chip-warn' },
  RulesOnly: { text: 'Rules only', chip: '' },
}
const NO_MODEL: Record<string, string> = {
  NotConfigured: 'No language model is configured.',
  Unavailable: 'The model could not be reached.',
  TimedOut: 'The model took too long.',
  Invalid: 'The model gave an unusable answer.',
}

const emailText = (label: string, e: IncidentEmail) =>
  ({
    None: null,
    Pending: `${label}: preparing`,
    Sent: `${label}: sent${e.at ? ` ${time(e.at)}` : ''}`,
    Failed: `${label}: failed. ${e.error ?? ''}`,
    NotConfigured: `${label}: not sent, email is not set up`,
  })[e.status]

function Evidence({ items }: { items: string[] }) {
  if (items.length === 0) return null
  return (
    <ul>
      {items.map((e, i) => (
        <li key={i}>{e}</li>
      ))}
    </ul>
  )
}

function RuleSide({ rules, error }: { rules: RuleDiagnosis | null; error: string | null }) {
  return (
    <section className="incident-side" data-testid="incident-rules">
      <h4>Rules</h4>
      {rules ? (
        <>
          <p>
            <b>{CAUSE[rules.cause] ?? rules.cause}</b>
          </p>
          <p className="muted">Rule score {Math.round(rules.confidence * 100)}%</p>
          <Evidence items={rules.evidence} />
          <p>Suggested fix: {rules.suggestedAction ? ACTION[rules.suggestedAction] : 'none'}</p>
        </>
      ) : (
        <p className="muted">{error ?? 'Working…'}</p>
      )}
    </section>
  )
}

function ModelSide({ model, minContext }: { model: ModelDiagnosis | null; minContext: number }) {
  return (
    <section className="incident-side" data-testid="incident-model">
      <h4>Language model</h4>
      {!model && <p className="muted">Working…</p>}
      {model && model.status !== 'Completed' && <p>{NO_MODEL[model.status]}</p>}
      {model?.status === 'Completed' && (
        <>
          <p>
            <b>{CAUSE[model.cause ?? ''] ?? model.cause}</b>
          </p>
          <p className="muted">Its own confidence: {model.confidence}</p>
          <Evidence items={model.evidence ?? []} />
          <p>Suggested fix: {ACTION[model.suggestedAction ?? ''] ?? model.suggestedAction}</p>
          {model.explanation && <p>{model.explanation}</p>}
        </>
      )}
      {model?.note && model.status !== 'NotConfigured' && <p className="muted">{model.note}</p>}
      {model && model.status !== 'NotConfigured' && (
        <p className="muted">
          {model.model} · {(model.durationMs / 1000).toFixed(1)} s · {model.toolCalls} tool call
          {model.toolCalls === 1 ? '' : 's'}
        </p>
      )}
      {model?.contextLength != null && model.contextLength < minContext && (
        <p className="exec-fail">
          The model was loaded with only {model.contextLength} tokens of context, so it may have missed data.
          See the README.
        </p>
      )}
    </section>
  )
}

function IncidentCard({
  incident: i,
  open,
  minContext,
  onReview,
}: {
  incident: Incident
  open: boolean
  minContext: number
  onReview: () => void
}) {
  const comparison = COMPARISON[i.comparison]
  return (
    <details
      className={`incident ${i.status === 'Open' ? 'incident-open' : ''} incident-${i.severity.toLowerCase()}`}
      open={open}
      data-testid="incident"
      data-comparison={i.comparison}
    >
      <summary>
        <b>#{i.id}</b> {i.kind === 'Backend' ? 'Backend error' : (CAUSE[i.rules?.cause ?? ''] ?? 'Machine')}{' '}
        <span className={`chip ${i.severity === 'Fault' ? 'chip-fault' : 'chip-warn'}`}>{i.severity}</span>{' '}
        <span className="chip" data-testid="incident-status">
          {i.status}
        </span>{' '}
        <span className={`chip ${comparison.chip}`} data-testid="incident-comparison">
          {comparison.text}
        </span>
        <span className="muted incident-line">
          Opened {time(i.openedAt)}
          {i.escalatedAt && ` · became a fault ${time(i.escalatedAt)}`}
          {i.closedAt && ` · closed ${time(i.closedAt)} (${i.closeReason})`}
        </span>
      </summary>

      {i.needsReview && (
        <p className="banner banner-warn" data-testid="incident-review">
          {i.comparison === 'Disagree'
            ? 'Needs your judgement: the rules and the language model disagree.'
            : 'Needs your judgement: the rules did not find a cause.'}
        </p>
      )}

      <div className="incident-compare">
        <RuleSide rules={i.rules} error={i.ruleError} />
        <ModelSide model={i.model} minContext={minContext} />
      </div>

      <h4>What was noticed</h4>
      <ul className="evidence" data-testid="incident-signals">
        {i.signals.map((s) => (
          <li key={`${s.source}:${s.code}`} className={`ev-${s.severity.toLowerCase()}`}>
            <span className="ev-src">
              {s.code}
              {s.count > 1 && ` ×${s.count}`}
            </span>{' '}
            <span className="ev-text">{s.detail}</span>
          </li>
        ))}
      </ul>

      {[
        emailText('Email', i.email),
        emailText('Follow-up', i.followUp),
        emailText('Disagreement email', i.disagreement),
      ]
        .filter((t) => t !== null)
        .map((t) => (
          <p key={t} className="muted incident-line" data-testid="incident-email">
            {t}
          </p>
        ))}
      {i.status === 'Open' && i.proposalId !== null && (
        <button className="btn" onClick={onReview} data-testid="incident-open-proposal">
          Review the proposed recovery
        </button>
      )}
    </details>
  )
}

/** Everything the monitor noticed, with the rules' and the model's diagnosis side by side. Read-only. */
export function IncidentsPanel({ onReview }: { onReview: () => void }) {
  const incidents = useIncidentStore((s) => s.incidents)
  const loaded = useIncidentStore((s) => s.loaded)
  const monitor = useIncidentStore((s) => s.monitor)

  return (
    <div data-testid="incidents-panel">
      <p className="muted safe-note" data-testid="monitor-status">
        {monitor === null
          ? 'Loading monitor status…'
          : !monitor.enabled
            ? 'Automatic monitoring is off.'
            : `Watching the machine. Model: ${monitor.model ?? 'none, rules only'}. Email: ${monitor.emailConfigured ? 'on' : 'not set up'}.`}{' '}
        The agent can only advise. Recoveries need your approval.
      </p>
      {incidents.length === 0 ? (
        <p className="empty" data-testid="incidents-empty">
          {loaded ? 'No incidents yet.' : 'Loading incidents…'}
        </p>
      ) : (
        incidents.map((i, n) => (
          <IncidentCard
            key={i.id}
            incident={i}
            open={n === 0}
            minContext={monitor?.minContextTokens ?? 0}
            onReview={onReview}
          />
        ))
      )}
    </div>
  )
}
