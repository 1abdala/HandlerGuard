import { COMPONENT_LABEL } from '../scenes/layout'
import type { AlarmView, EvidenceItem, StoredReport } from '../types/diagnostics'
import { groupAlarms } from './alarmGroups'

const VERDICT_LABEL: Record<string, string> = {
  FaultIdentified: 'Fault identified',
  EarlyWarning: 'Early warning',
  NoFaultDetected: 'No fault detected',
  Undetermined: 'Undetermined',
  InsufficientEvidence: 'Insufficient evidence',
}

const verdictClass = (v: string) =>
  v === 'FaultIdentified'
    ? 'chip-fault'
    : v === 'EarlyWarning'
      ? 'chip-warn'
      : v === 'NoFaultDetected'
        ? 'chip-ok'
        : ''

/** One row per item: source | observation, with the left border coloured by severity (neutral unless warning or fault). */
function EvidenceList({ items, testId }: { items: EvidenceItem[]; testId: string }) {
  return (
    <ul className="evidence" data-testid={testId}>
      {items.map((e, i) => (
        <li key={i} className={`ev-${e.severity.toLowerCase()}`}>
          <span className="ev-src">{e.source}</span> <span className="ev-text">{e.observation}</span>
        </li>
      ))}
    </ul>
  )
}

const occurrenceText = (a: AlarmView) =>
  `${COMPONENT_LABEL[a.component]} · sim ${a.raisedAtSimTime.toFixed(1)} s · ${a.message}`

/** One chip per distinct alarm with a count for repeats; each occurrence stays listed below with its own details. */
function RelevantAlarms({ alarms }: { alarms: AlarmView[] }) {
  const groups = groupAlarms(alarms)
  return (
    <section>
      <h3>Relevant alarms</h3>
      <ul className="chips" data-testid="report-alarms">
        {groups.map((g) => (
          <li
            key={g.key}
            className={`chip chip-${g.severity === 'Fault' ? 'fault' : 'warn'}`}
            title={g.occurrences.map(occurrenceText).join('\n')}
            data-count={g.occurrences.length}
          >
            {g.code}
            {g.ambiguous && ` · ${COMPONENT_LABEL[g.component]}`}
            {g.occurrences.length > 1 && <b className="chip-count"> ×{g.occurrences.length}</b>}
          </li>
        ))}
      </ul>
      {groups.length < alarms.length && (
        <details className="alarm-occurrences">
          <summary className="muted">All occurrences ({alarms.length})</summary>
          <ul className="evidence" data-testid="report-alarm-occurrences">
            {alarms.map((a) => (
              <li key={a.id} className={`ev-${a.severity.toLowerCase()}`}>
                <span className="ev-src">{a.code}</span> <span className="ev-text">{occurrenceText(a)}</span>
              </li>
            ))}
          </ul>
        </details>
      )}
    </section>
  )
}

/** Diagnostic report: issue, root cause, confidence, supporting evidence, alarms and recommended actions. */
export function ReportView({
  stored,
  showRecommendations = true,
}: {
  stored: StoredReport
  /** The diagnosis panel renders the recommendation itself, as a separate step from the diagnosis. */
  showRecommendations?: boolean
}) {
  const r = stored.report
  const pct = Math.round(r.confidence * 100)
  const supporting = r.evidence.filter((e) => e.supports === 'supports')
  const other = r.evidence.filter((e) => e.supports !== 'supports')
  const llmText = stored.narrativeSource === 'llm'

  return (
    <article
      className="report"
      data-testid="diagnostic-report"
      data-verdict={r.verdict}
      data-root-cause={r.rootCauseKey}
    >
      <header className="report-head">
        <span className={`chip ${verdictClass(r.verdict)}`} data-testid="report-verdict">
          {VERDICT_LABEL[r.verdict] ?? r.verdict}
        </span>
        {r.affectedComponent && <span className="chip">{COMPONENT_LABEL[r.affectedComponent]}</span>}
        <span
          className="muted report-src"
          title={stored.narrativeNote ?? undefined}
          data-testid="report-source"
        >
          {stored.mode === 'LlmAssisted' ? `LLM-assisted · ${stored.llmModel ?? ''}` : 'Deterministic rules'}
        </span>
      </header>

      <h4 data-testid="report-issue">{r.detectedIssue}</h4>

      <dl className="report-facts">
        <dt>Root cause (rule engine)</dt>
        <dd data-testid="report-root-cause">{r.suspectedRootCause}</dd>
        <dt>Confidence</dt>
        <dd>
          <span className="conf-bar" aria-hidden>
            <span
              style={{ width: `${pct}%` }}
              className={`conf-fill conf-${r.confidenceLevel.toLowerCase()}`}
            />
          </span>{' '}
          <span data-testid="report-confidence">
            {pct}% ({r.confidenceLevel})
          </span>
        </dd>
        <dt>Operational impact</dt>
        <dd>{r.operationalImpact}</dd>
      </dl>

      {r.explanation && (
        <section>
          <h3>
            {llmText
              ? 'Explanation (written by the language model)'
              : 'Explanation (generated from the rules)'}
          </h3>
          <p className="explanation" data-testid="report-explanation" data-source={stored.narrativeSource}>
            {r.explanation}
          </p>
          <p className="muted note" data-testid="explanation-caveat">
            {llmText
              ? 'Wording only: every number, unit and alarm code in this text was checked against the tool evidence below. The diagnosis itself comes from the rules, not from the model.'
              : 'Template text built from the rule engine result and the measurements below; no language model was used.'}
          </p>
          {stored.narrativeNote && <p className="muted note">{stored.narrativeNote}</p>}
        </section>
      )}

      <section>
        <h3>Supporting evidence</h3>
        {supporting.length === 0 ? (
          <p className="empty">No supporting measurements.</p>
        ) : (
          <EvidenceList items={supporting} testId="report-evidence" />
        )}
        {other.length > 0 && (
          <details>
            <summary className="muted">Ruled out / context ({other.length})</summary>
            <EvidenceList items={other} testId="report-context" />
          </details>
        )}
      </section>

      {r.relevantAlarms.length > 0 && <RelevantAlarms alarms={r.relevantAlarms} />}

      {showRecommendations && r.recommendedActions.length > 0 && (
        <section>
          <h3>Recommended actions</h3>
          <ol className="actions">
            {r.recommendedActions.map((a, i) => (
              <li key={i}>{a}</li>
            ))}
          </ol>
        </section>
      )}

      {r.limitations.length > 0 && (
        <section>
          <h3>Limitations</h3>
          <ul className="limits">
            {r.limitations.map((l, i) => (
              <li key={i}>{l}</li>
            ))}
          </ul>
        </section>
      )}
    </article>
  )
}
