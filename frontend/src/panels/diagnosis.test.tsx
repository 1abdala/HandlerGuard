import { act, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { useAgentStore } from '../store/agentStore'
import { useAppStore } from '../store/appStore'
import { useMachineStore } from '../store/machineStore'
import { CONFIG, makeInvestigation, makeProposal, makeSnapshot, makeStep } from '../test/fixtures'
import { DiagnosisPanel } from './DiagnosisPanel'
import { HistoryPanel } from './HistoryPanel'

const json = (body: unknown, status = 200) =>
  new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const stubFetch = (handler: (url: string, init?: RequestInit) => Response) => {
  const fn = vi.fn(async (url: string, init?: RequestInit) => handler(url, init))
  vi.stubGlobal('fetch', fn)
  return fn
}

beforeEach(() => {
  useAppStore.setState({ connection: 'connected' })
  useMachineStore.setState({ view: makeSnapshot({ state: 'Faulted' }), config: CONFIG })
  useAgentStore.setState({
    status: { mode: 'Deterministic', llmConfigured: false, model: null, tools: [] },
    investigation: null,
    proposals: [],
    historyVersion: 0,
    operator: 'operator',
    error: null,
  })
})
afterEach(() => vi.unstubAllGlobals())

const withSession = (sessionId: number) => {
  const base = makeInvestigation({ proposal: null })
  return { ...base, report: base.report ? { ...base.report, sessionId } : null }
}

describe('DiagnosisPanel', () => {
  it('shows an empty state and a deterministic-mode indicator before any investigation', () => {
    render(<DiagnosisPanel />)
    expect(screen.getByTestId('diagnosis-empty')).toBeInTheDocument()
    expect(screen.getByTestId('agent-mode')).toHaveTextContent('Deterministic')
    expect(screen.getByTestId('run-diagnosis')).toBeEnabled()
  })

  it('disables diagnosis until the simulation has started', () => {
    useMachineStore.setState({ view: makeSnapshot({ mode: 'Stopped', state: 'Idle' }) })
    render(<DiagnosisPanel />)
    expect(screen.getByTestId('run-diagnosis')).toBeDisabled()
    expect(screen.getByTestId('diagnosis-empty')).toHaveTextContent(/Start the simulation/)
  })

  it('starts an investigation through the API and shows it as running', async () => {
    const running = makeInvestigation({ status: 'Running', steps: [], report: null, proposal: null })
    const fetchMock = stubFetch(() => json(running, 202))
    render(<DiagnosisPanel />)

    await userEvent.click(screen.getByTestId('run-diagnosis'))

    expect(fetchMock).toHaveBeenCalledWith(
      '/api/diagnostics/run',
      expect.objectContaining({ method: 'POST' }),
    )
    expect(await screen.findByTestId('agent-running')).toBeInTheDocument()
    expect(screen.getByTestId('run-diagnosis')).toBeDisabled()
  })

  it('streams tool activity into the timeline as agent progress arrives', () => {
    render(<DiagnosisPanel />)
    act(() => {
      useAgentStore.setState({
        investigation: makeInvestigation({ status: 'Running', steps: [], report: null, proposal: null }),
      })
    })
    act(() => useAgentStore.getState().pushStep('inv-1', makeStep(1)))
    act(() => useAgentStore.getState().pushStep('inv-1', makeStep(2, { title: 'GetAlarmHistory(20)' })))
    act(() => useAgentStore.getState().pushStep('inv-1', makeStep(2, { title: 'duplicate ignored' })))

    const steps = screen.getAllByTestId('agent-step')
    expect(steps).toHaveLength(2)
    expect(steps[1]).toHaveTextContent('GetAlarmHistory(20)')
    expect(screen.getByTestId('agent-running')).toBeInTheDocument()
  })

  it('renders the report with evidence, confidence, alarms and a pending proposal', () => {
    useAgentStore.setState({ investigation: makeInvestigation(), proposals: [makeProposal()] })
    render(<DiagnosisPanel />)

    expect(screen.getByTestId('report-verdict')).toHaveTextContent('Fault identified')
    expect(screen.getByTestId('report-issue')).toHaveTextContent('cannot hold vacuum')
    expect(screen.getByTestId('report-root-cause')).toHaveTextContent('Vacuum leak')
    expect(screen.getByTestId('report-confidence')).toHaveTextContent('88% (High)')
    expect(within(screen.getByTestId('report-evidence')).getByText(/38\.2 kPa vs 70 kPa/)).toBeInTheDocument()
    expect(screen.getByTestId('report-alarms')).toHaveTextContent('VAC_LEAK')
    expect(screen.getByTestId('report-explanation')).toHaveTextContent('38.2 kPa')
    expect(screen.getByTestId('report-source')).toHaveTextContent('Deterministic rules')
    expect(screen.getByTestId('proposal-action')).toHaveTextContent('Replace vacuum cup')
    expect(screen.getByTestId('proposal-status')).toHaveTextContent('Awaiting your decision')
    expect(screen.getByTestId('approve-btn')).toBeEnabled()
  })

  it('keeps the evidence source and description in separate cells, without the event-log row class', () => {
    useAgentStore.setState({ investigation: makeInvestigation(), proposals: [] })
    render(<DiagnosisPanel />)

    const rows = document.querySelectorAll('.evidence li')
    expect(rows).toHaveLength(2) // supporting + ruled out
    for (const row of rows) {
      expect(row).not.toHaveClass('ev')
      expect(row.children).toHaveLength(2)
      expect(row.children[0]).toHaveTextContent(/^CompareWithBaseline$/)
      expect(row.children[1]).not.toHaveTextContent('CompareWithBaseline')
    }
  })

  it.each([
    ['supporting', 'supports', 'report-evidence'],
    ['ruled out / context', 'ruled_out', 'report-context'],
  ])('marks every %s evidence row with its own severity', (_, supports, testId) => {
    const inv = makeInvestigation()
    const item = inv.report!.report.evidence[0]
    inv.report!.report.evidence = ['Info', 'Warning', 'Fault'].map((severity) => ({
      ...item,
      severity,
      supports,
    }))
    useAgentStore.setState({ investigation: inv, proposals: [] })
    render(<DiagnosisPanel />)

    const rows = Array.from(screen.getByTestId(testId).children)
    expect(rows.map((r) => r.className)).toEqual(['ev-info', 'ev-warning', 'ev-fault'])
  })

  it('shows that the report was produced by an LLM when it was', () => {
    const inv = makeInvestigation()
    inv.report!.mode = 'LlmAssisted'
    inv.report!.llmModel = 'llama3.1'
    useAgentStore.setState({ investigation: inv, proposals: [] })
    render(<DiagnosisPanel />)
    expect(screen.getByTestId('report-source')).toHaveTextContent('LLM-assisted · llama3.1')
  })

  it('states clearly when the evidence is insufficient and offers no approval controls', () => {
    const inv = makeInvestigation({ proposal: null })
    inv.report!.report = {
      ...inv.report!.report,
      verdict: 'InsufficientEvidence',
      detectedIssue: 'Not enough data to diagnose',
      confidence: 0.2,
      confidenceLevel: 'Low',
      recommendedRecovery: null,
      limitations: ['Only 3 s of telemetry available'],
    }
    useAgentStore.setState({ investigation: inv, proposals: [] })
    render(<DiagnosisPanel />)
    expect(screen.getByTestId('report-verdict')).toHaveTextContent('Insufficient evidence')
    expect(screen.getByText(/Only 3 s of telemetry/)).toBeInTheDocument()
    expect(screen.queryByTestId('approve-btn')).not.toBeInTheDocument()
  })

  it('shows failed investigations and API errors', async () => {
    useAgentStore.setState({
      investigation: makeInvestigation({
        status: 'Failed',
        report: null,
        proposal: null,
        error: 'Start the simulation first.',
      }),
    })
    render(<DiagnosisPanel />)
    expect(screen.getByTestId('investigation-failed')).toHaveTextContent('Start the simulation first.')

    stubFetch(() =>
      json({ status: 409, title: 'Conflict', detail: 'A diagnostic investigation is already running.' }, 409),
    )
    await userEvent.click(screen.getByTestId('run-diagnosis'))
    expect(await screen.findByTestId('diagnosis-error')).toHaveTextContent('already running')
  })
})

describe('Diagnosis, recommendation and execution are separate steps', () => {
  it('labels the three phases and says that nothing has been executed before a decision', () => {
    useAgentStore.setState({
      investigation: makeInvestigation(),
      proposals: [makeProposal({ status: 'Pending' })],
    })
    render(<DiagnosisPanel />)

    expect(screen.getByTestId('phase-diagnosis')).toHaveTextContent(
      'what the rules established from simulator data',
    )
    expect(screen.getByTestId('phase-recommendation')).toHaveTextContent('proposed only, nothing has run')
    expect(screen.getByTestId('phase-execution')).toHaveTextContent('what the simulator actually did')
    expect(screen.getByTestId('nothing-executed')).toBeInTheDocument()
    // the proposal waiting for a decision is under Recommendation, never under Execution
    expect(
      within(screen.getByTestId('phase-recommendation')).getByTestId('proposal-card'),
    ).toBeInTheDocument()
    expect(
      within(screen.getByTestId('phase-execution')).queryByTestId('proposal-card'),
    ).not.toBeInTheDocument()
  })

  it('moves a proposal to Execution once it has been decided, and says a rejection ran nothing', () => {
    useAgentStore.setState({
      investigation: makeInvestigation({ proposal: null }),
      proposals: [
        makeProposal({ id: 7, status: 'Rejected', decidedBy: 'bob', decisionNote: 'inspect first' }),
      ],
    })
    render(<DiagnosisPanel />)

    expect(within(screen.getByTestId('phase-execution')).getByTestId('proposal-card')).toHaveAttribute(
      'data-status',
      'Rejected',
    )
    expect(screen.getByTestId('proposal-status-note')).toHaveTextContent('No recovery was run')
    expect(screen.getByTestId('no-pending-proposal')).toBeInTheDocument()
  })

  it('never presents an LLM-written explanation as evidence', () => {
    const base = makeInvestigation()
    useAgentStore.setState({
      investigation: {
        ...base,
        report: base.report
          ? { ...base.report, mode: 'LlmAssisted', narrativeSource: 'llm', llmModel: 'm' }
          : null,
      },
      proposals: [],
    })
    render(<DiagnosisPanel />)

    expect(screen.getByTestId('explanation-caveat')).toHaveTextContent('Wording only')
    expect(screen.getByTestId('explanation-caveat')).toHaveTextContent(
      'diagnosis itself comes from the rules',
    )
  })

  it('explains an expired proposal and offers no way to approve it', () => {
    useAgentStore.setState({
      investigation: makeInvestigation({ proposal: null }),
      proposals: [makeProposal({ id: 7, status: 'Expired' })],
    })
    render(<DiagnosisPanel />)

    expect(screen.getByTestId('proposal-status-note')).toHaveTextContent('can no longer be approved')
    expect(screen.queryByTestId('approve-btn')).not.toBeInTheDocument()
  })
})

describe('Recovery approval', () => {
  it('requires a reason to reject and none to approve', async () => {
    useAgentStore.setState({
      investigation: makeInvestigation(),
      proposals: [makeProposal({ status: 'Pending' })],
    })
    render(<DiagnosisPanel />)

    expect(screen.getByTestId('approve-btn')).toBeEnabled()
    expect(screen.getByTestId('reject-btn')).toBeDisabled()
    await userEvent.type(screen.getByLabelText('Decision note'), '   ')
    expect(screen.getByTestId('reject-btn')).toBeDisabled()
    await userEvent.type(screen.getByLabelText('Decision note'), 'inspect cup first')
    expect(screen.getByTestId('reject-btn')).toBeEnabled()
  })

  it('cannot approve, reject or run a diagnosis while the connection to the backend is down', () => {
    useAppStore.setState({ connection: 'disconnected' })
    useAgentStore.setState({ investigation: makeInvestigation(), proposals: [makeProposal()] })
    render(<DiagnosisPanel />)

    expect(screen.getByTestId('approve-btn')).toBeDisabled()
    expect(screen.getByTestId('reject-btn')).toBeDisabled()
    expect(screen.getByTestId('run-diagnosis')).toBeDisabled()
  })

  it('cannot approve or reject until the operator has entered a name', async () => {
    useAgentStore.setState({ investigation: makeInvestigation(), proposals: [makeProposal()], operator: '' })
    const fetchMock = stubFetch(() => json(makeProposal({ status: 'Executing' })))
    render(<DiagnosisPanel />)

    expect(screen.getByTestId('approve-btn')).toBeDisabled()
    expect(screen.getByTestId('reject-btn')).toBeDisabled()
    expect(screen.getByTestId('operator-required')).toBeInTheDocument()
    await userEvent.click(screen.getByTestId('approve-btn'))
    expect(fetchMock).not.toHaveBeenCalled()

    await userEvent.type(screen.getByTestId('operator-name'), 'dana')
    expect(screen.getByTestId('approve-btn')).toBeEnabled()
    await userEvent.click(screen.getByTestId('approve-btn'))
    expect(JSON.parse(String(fetchMock.mock.calls[0][1]?.body))).toEqual({
      action: 'ReplaceVacuumCup',
      operator: 'dana',
    })
  })

  it('treats a whitespace-only name as no name', () => {
    useAgentStore.setState({
      investigation: makeInvestigation(),
      proposals: [makeProposal()],
      operator: '   ',
    })
    render(<DiagnosisPanel />)
    expect(screen.getByTestId('approve-btn')).toBeDisabled()
  })

  it('approving sends the proposal id, the exact proposed action and the operator, and shows the result', async () => {
    useAgentStore.setState({ investigation: makeInvestigation(), proposals: [makeProposal()] })
    const fetchMock = stubFetch(() =>
      json(
        makeProposal({
          status: 'Executing',
          decidedBy: 'operator',
          executions: [{ attempt: 1, startedAt: 'x', completedAt: null, success: null, result: null }],
        }),
      ),
    )
    render(<DiagnosisPanel />)

    await userEvent.click(screen.getByTestId('approve-btn'))

    const [url, init] = fetchMock.mock.calls[0]
    expect(url).toBe('/api/recovery/proposals/7/approve')
    expect(JSON.parse(String(init?.body))).toEqual({ action: 'ReplaceVacuumCup', operator: 'operator' })
    await waitFor(() => expect(screen.getByTestId('proposal-status')).toHaveTextContent('Executing'))
    expect(screen.queryByTestId('approve-btn')).not.toBeInTheDocument()
  })

  it('rejecting sends the note and removes the approval controls', async () => {
    useAgentStore.setState({ investigation: makeInvestigation(), proposals: [makeProposal()] })
    const fetchMock = stubFetch(() =>
      json(makeProposal({ status: 'Rejected', decidedBy: 'operator', decisionNote: 'check first' })),
    )
    render(<DiagnosisPanel />)

    await userEvent.type(screen.getByLabelText('Decision note'), 'check first')
    await userEvent.click(screen.getByTestId('reject-btn'))

    const [url, init] = fetchMock.mock.calls[0]
    expect(url).toBe('/api/recovery/proposals/7/reject')
    expect(JSON.parse(String(init?.body))).toEqual({ note: 'check first', operator: 'operator' })
    await waitFor(() => expect(screen.getByTestId('proposal-status')).toHaveTextContent('Rejected'))
    expect(screen.getByTestId('proposal-decision')).toHaveTextContent('Rejected by operator — check first')
    expect(screen.queryByTestId('reject-btn')).not.toBeInTheDocument()
  })

  it('reports backend rejections of an approval without changing the proposal', async () => {
    useAgentStore.setState({ investigation: makeInvestigation(), proposals: [makeProposal()] })
    stubFetch(() =>
      json(
        {
          status: 409,
          title: 'Conflict',
          detail: 'Proposal is no longer pending.',
          code: 'proposal_not_pending',
        },
        409,
      ),
    )
    render(<DiagnosisPanel />)

    await userEvent.click(screen.getByTestId('approve-btn'))

    expect(await screen.findByTestId('proposal-error')).toHaveTextContent('no longer pending')
    expect(screen.getByTestId('proposal-status')).toHaveTextContent('Awaiting your decision')
    expect(screen.getByTestId('approve-btn')).toBeEnabled()
  })

  it('shows execution failures and keeps previous decisions visible', () => {
    useAgentStore.setState({
      investigation: makeInvestigation({ proposal: null }),
      proposals: [
        makeProposal({ id: 9, status: 'Pending' }),
        makeProposal({
          id: 8,
          status: 'Failed',
          decidedBy: 'alice',
          executions: [
            { attempt: 1, startedAt: 'x', completedAt: 'y', success: false, result: 'Fault still present' },
          ],
        }),
        makeProposal({ id: 6, status: 'Rejected', decidedBy: 'bob', decisionNote: 'not now' }),
      ],
    })
    render(<DiagnosisPanel />)

    const cards = screen.getAllByTestId('proposal-card')
    expect(cards.map((c) => c.getAttribute('data-status'))).toEqual(['Pending', 'Failed', 'Rejected'])
    expect(screen.getByText(/Attempt 1: failed — Fault still present/)).toBeInTheDocument()
    expect(screen.getAllByTestId('approve-btn')).toHaveLength(1)
  })

  it('does not show decided proposals of earlier machine sessions as part of the current run', () => {
    // Regression: proposals are stored across sessions and the list endpoint returns all of them. A second run once showed
    // the previous run's "Recovered" card next to its own, so a count of recoveries was wrong.
    useAgentStore.setState({
      investigation: withSession(5),
      proposals: [
        makeProposal({ id: 12, sessionId: 5, status: 'Failed', decidedBy: 'alice' }),
        makeProposal({ id: 4, sessionId: 2, status: 'Succeeded', decidedBy: 'bob' }),
        makeProposal({ id: 3, sessionId: 2, status: 'Rejected', decidedBy: 'bob' }),
      ],
    })
    render(<DiagnosisPanel />)

    expect(screen.getAllByTestId('proposal-card').map((c) => c.getAttribute('data-status'))).toEqual([
      'Failed',
    ])
  })

  it('shows no decided proposals before the current session has had an investigation', () => {
    useAgentStore.setState({
      investigation: null,
      proposals: [makeProposal({ id: 4, sessionId: 2, status: 'Succeeded' })],
    })
    render(<DiagnosisPanel />)

    expect(screen.queryByTestId('proposal-card')).not.toBeInTheDocument()
  })

  it('applies recovery progress pushed over SignalR', () => {
    useAgentStore.setState({
      investigation: makeInvestigation(),
      proposals: [makeProposal({ status: 'Executing' })],
    })
    render(<DiagnosisPanel />)
    act(() =>
      useAgentStore.getState().upsertProposal(makeProposal({ status: 'Succeeded', decidedBy: 'alice' })),
    )
    expect(screen.getByTestId('proposal-status')).toHaveTextContent('Recovered')
    expect(useAgentStore.getState().proposals).toHaveLength(1)
  })
})

describe('HistoryPanel', () => {
  const session = {
    id: 1,
    startedAt: '2026-01-01T08:00:00Z',
    endedAt: '2026-01-01T08:10:00Z',
    endReason: 'shutdown',
    simDurationSec: 300,
    processed: 22,
    passed: 20,
    failed: 2,
    dropped: 1,
    pickFailures: 4,
    faultCount: 1,
    availabilityPct: 91,
    reportCount: 1,
    proposalCount: 1,
  }

  const history = (overrides?: (url: string) => Response | undefined) =>
    stubFetch((url) => {
      const custom = overrides?.(url)
      if (custom) return custom
      if (url.startsWith('/api/history/sessions/1'))
        return json({
          session,
          faults: [
            {
              id: 1,
              scenario: 'VacuumLeak',
              affectedComponent: 'PickArm',
              injectedAt: '2026-01-01T08:01:00Z',
              faultedAt: '2026-01-01T08:02:00Z',
              resolvedAt: '2026-01-01T08:04:00Z',
              status: 'Resolved',
              resolution: 'recovery',
              faultAlarmCodes: 'VAC_LEAK',
              reports: [
                {
                  id: 3,
                  createdAt: '2026-01-01T08:02:10Z',
                  mode: 'Deterministic',
                  verdict: 'FaultIdentified',
                  rootCauseKey: 'vacuum_leak_pick_arm',
                  confidence: 0.88,
                  detectedIssue: 'Pick arm cannot hold vacuum',
                  narrativeSource: 'deterministic',
                },
              ],
              proposals: [makeProposal({ status: 'Succeeded', decidedBy: 'alice' })],
            },
          ],
          unlinkedReports: [],
          alarms: [],
          telemetry: [],
        })
      if (url.startsWith('/api/history/sessions')) return json([session])
      if (url.startsWith('/api/history/audit'))
        return json([
          {
            id: 1,
            timestamp: '2026-01-01T08:03:00Z',
            actor: 'alice',
            action: 'RecoveryApproved',
            entityType: 'RecoveryProposal',
            entityId: '7',
            sessionId: 1,
            details: null,
          },
        ])
      return json({}, 404)
    })

  it('lists sessions and traces fault → report → recovery → audit for the selected one', async () => {
    history()
    render(<HistoryPanel />)

    expect(await screen.findByTestId('session-row')).toHaveTextContent('Session 1')
    const fault = await screen.findByTestId('history-fault')
    expect(fault).toHaveAttribute('data-status', 'Resolved')
    expect(fault).toHaveTextContent('VacuumLeak')
    expect(within(fault).getByTestId('history-report')).toHaveTextContent('Report #3')
    expect(within(fault).getByTestId('proposal-status')).toHaveTextContent('Recovered')
    expect(screen.getByTestId('audit-list')).toHaveTextContent('RecoveryApproved')
    expect(screen.getByTestId('audit-list')).toHaveTextContent('by alice')
  })

  it('shows an empty state when nothing has been recorded', async () => {
    stubFetch(() => json([]))
    render(<HistoryPanel />)
    expect(await screen.findByTestId('history-empty')).toBeInTheDocument()
  })

  it('shows an error when the history cannot be loaded', async () => {
    stubFetch(() => json({ status: 500, title: 'Error', detail: 'database unavailable' }, 500))
    render(<HistoryPanel />)
    expect(await screen.findByTestId('history-error')).toHaveTextContent('database unavailable')
  })

  it('refetches when new records are announced', async () => {
    const fetchMock = history()
    render(<HistoryPanel />)
    await screen.findByTestId('history-fault')
    const before = fetchMock.mock.calls.filter(([u]) => u === '/api/history/sessions').length

    act(() => useAgentStore.getState().touchHistory())

    await waitFor(() =>
      expect(fetchMock.mock.calls.filter(([u]) => u === '/api/history/sessions').length).toBe(before + 1),
    )
  })
})
