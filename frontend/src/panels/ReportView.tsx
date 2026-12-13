import { COMPONENT_LABEL } from '../scenes/layout'
import type { StoredReport } from '../types/diagnostics'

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
          <ul className="evidence" data-testid="report-evidence">
            {supporting.map((e, i) => (
              <li key={i} className={`ev ev-${e.severity.toLowerCase()}`}>
                <span className="ev-src">{e.source}</span> {e.observation}
              </li>
            ))}
          </ul>
        )}
        {other.length > 0 && (
          <details>
            <summary className="muted">Ruled out / context ({other.length})</summary>
            <ul className="evidence">
              {other.map((e, i) => (
                <li key={i} className="ev ev-normal">
                  <span className="ev-src">{e.source}</span> {e.observation}
                </li>
              ))}
            </ul>
          </details>
        )}
      </section>

      {r.relevantAlarms.length > 0 && (
        <section>
          <h3>Relevant alarms</h3>
          <ul className="chips" data-testid="report-alarms">
            {r.relevantAlarms.map((a) => (
              <li
                key={a.id}
                className={`chip chip-${a.severity === 'Fault' ? 'fault' : 'warn'}`}
                title={a.message}
              >
                {a.code}
              </li>
            ))}
          </ul>
        </section>
      )}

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
