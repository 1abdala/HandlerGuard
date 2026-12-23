import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import { useIncidentStore } from '../store/incidentStore'
import type { Incident, ModelDiagnosis } from '../types/diagnostics'
import { IncidentsPanel } from './IncidentsPanel'

const model = (over: Partial<ModelDiagnosis> = {}): ModelDiagnosis => ({
  status: 'Completed',
  model: 'qwen3:4b',
  cause: 'vacuum_leak_pick_arm',
  confidence: 'high',
  evidence: ['Hold vacuum is 43 kPa.'],
  suggestedAction: 'ReplaceVacuumCup',
  explanation: 'The cup probably leaks.',
  note: null,
  durationMs: 21500,
  toolCalls: 3,
  contextLength: 8192,
  ...over,
})
const mail = { status: 'None', at: null, error: null } as const
const incident = (over: Partial<Incident> = {}): Incident => ({
  id: 1,
  sessionId: 1,
  kind: 'Machine',
  status: 'Open',
  severity: 'Fault',
  signals: [
    { source: 'alarm', code: 'VAC_LOW', severity: 'Warning', component: 'PickArm', detail: 'Low.', count: 3 },
  ],
  openedAt: '2026-12-23T04:00:00Z',
  escalatedAt: null,
  closedAt: null,
  closeReason: null,
  proposalId: 7,
  rules: {
    reportId: 1,
    verdict: 'FaultIdentified',
    cause: 'vacuum_leak_pick_arm',
    causeText: 'Leak',
    confidence: 0.94,
    issue: 'Cannot hold vacuum',
    evidence: ['Related alarms raised.'],
    suggestedAction: 'ReplaceVacuumCup',
    recommendedActions: [],
  },
  ruleError: null,
  model: model(),
  comparison: 'Agree',
  needsReview: false,
  email: { status: 'Sent', at: '2026-12-23T04:01:00Z', error: null },
  followUp: mail,
  disagreement: mail,
  ...over,
})
const show = (...incidents: Incident[]) => {
  useIncidentStore.setState({ incidents, loaded: true })
  const onReview = vi.fn()
  render(<IncidentsPanel onReview={onReview} />)
  return onReview
}

beforeEach(() =>
  useIncidentStore.setState({
    incidents: [],
    loaded: false,
    monitor: { enabled: true, model: 'qwen3:4b', minContextTokens: 8192, emailConfigured: true },
  }),
)

describe('IncidentsPanel', () => {
  it('shows both diagnoses side by side, the signals and the email status', () => {
    show(incident())
    expect(screen.getByTestId('incident-rules')).toHaveTextContent('Vacuum leak at the pick arm')
    expect(screen.getByTestId('incident-model')).toHaveTextContent('Hold vacuum is 43 kPa.')
    expect(screen.getByTestId('incident-model')).toHaveTextContent('21.5 s · 3 tool calls')
    expect(screen.getByTestId('incident-comparison')).toHaveTextContent('Both agree')
    expect(screen.getByTestId('incident-signals')).toHaveTextContent('VAC_LOW ×3')
    expect(screen.getByTestId('incident-email')).toHaveTextContent('Email: sent')
    expect(screen.queryByTestId('incident-review')).not.toBeInTheDocument()
  })

  it('flags a disagreement for a person', () => {
    show(
      incident({
        comparison: 'Disagree',
        needsReview: true,
        model: model({ cause: 'axis_positioning_drift' }),
      }),
    )
    expect(screen.getByTestId('incident-review')).toHaveTextContent('disagree')
    expect(screen.getByTestId('incident-model')).toHaveTextContent('Axis positioning drift')
  })

  it('shows the extra email about a late disagreement', () => {
    show(
      incident({
        comparison: 'Disagree',
        disagreement: { status: 'Sent', at: '2026-12-23T04:09:00Z', error: null },
      }),
    )
    expect(screen.getAllByTestId('incident-email')[1]).toHaveTextContent('Disagreement email: sent')
  })

  it.each([
    ['Unavailable', 'could not be reached'],
    ['TimedOut', 'took too long'],
    ['Invalid', 'unusable answer'],
    ['NotConfigured', 'No language model is configured'],
  ] as const)('says why there is no model diagnosis (%s) and keeps the rules', (status, text) => {
    show(incident({ comparison: 'RulesOnly', model: model({ status, cause: null, evidence: null }) }))
    expect(screen.getByTestId('incident-model')).toHaveTextContent(text)
    expect(screen.getByTestId('incident-comparison')).toHaveTextContent('Rules only')
    expect(screen.getByTestId('incident-rules')).toHaveTextContent('Replace vacuum cup')
  })

  it('warns when the model was loaded with too little context', () => {
    show(incident({ model: model({ contextLength: 4096 }) }))
    expect(screen.getByTestId('incident-model')).toHaveTextContent('only 4096 tokens')
  })

  it('offers no approval itself, only a way to the proposal', async () => {
    const onReview = show(incident())
    const buttons = within(screen.getByTestId('incidents-panel')).getAllByRole('button')
    expect(buttons).toHaveLength(1)
    await userEvent.click(buttons[0])
    expect(onReview).toHaveBeenCalledOnce()
  })

  it('keeps the newest incident first when updates arrive out of order', () => {
    useIncidentStore.getState().upsert(incident({ id: 2 }))
    useIncidentStore.getState().upsert(incident({ id: 1 }))
    useIncidentStore.getState().upsert(incident({ id: 1, status: 'Closed' }))
    expect(useIncidentStore.getState().incidents.map((i) => [i.id, i.status])).toEqual([
      [2, 'Open'],
      [1, 'Closed'],
    ])
  })

  it('says when monitoring is off and when there is nothing to show', () => {
    useIncidentStore.setState({
      monitor: { enabled: false, model: null, minContextTokens: 8192, emailConfigured: false },
    })
    show()
    expect(screen.getByTestId('monitor-status')).toHaveTextContent('Automatic monitoring is off')
    expect(screen.getByTestId('incidents-empty')).toHaveTextContent('No incidents yet')
  })
})
