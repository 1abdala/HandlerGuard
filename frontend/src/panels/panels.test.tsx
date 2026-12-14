import { render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { CONFIG, makeAlarm, makeSample, makeSnapshot, withComponentStatus } from '../test/fixtures'
import { useAppStore } from '../store/appStore'
import { useMachineStore } from '../store/machineStore'
import { AlarmPanel, prioritise } from './AlarmPanel'
import { ComponentInspector } from './ComponentInspector'
import { OperatorBar } from './OperatorBar'
import { TelemetryPanel } from './TelemetryPanel'
import { ViewportOverlay } from './ViewportOverlay'

const CATALOG = [
  {
    type: 'VacuumLeak' as const,
    name: 'Vacuum leak',
    description: '',
    component: 'PickArm' as const,
    expectedSymptoms: [],
    recoveryAction: 'ReplaceVacuumCup',
  },
  {
    type: 'AxisDrift' as const,
    name: 'Axis positioning drift',
    description: '',
    component: 'PositioningStage' as const,
    expectedSymptoms: [],
    recoveryAction: 'RecalibrateAxis',
  },
]

const reset = () => {
  useAppStore.setState({ connection: 'connected' })
  useMachineStore.setState({
    view: null,
    config: CONFIG,
    faultCatalog: CATALOG,
    telemetry: [],
    alarmHistory: [],
    events: [],
    selected: null,
    commandError: null,
    focus: { target: 'Overview', token: 0 },
  })
}

beforeEach(reset)
afterEach(() => vi.unstubAllGlobals())

describe('TelemetryPanel', () => {
  it('shows a loading state before the first snapshot', () => {
    render(<TelemetryPanel />)
    expect(screen.getByTestId('telemetry-loading')).toBeInTheDocument()
  })

  it('renders every required measurement from the live snapshot', () => {
    useMachineStore.setState({
      view: makeSnapshot({
        telemetry: makeSample({
          vacuumKpa: 69.8,
          motorCurrentA: 1.234,
          positioningErrorUm: 7.5,
          temperatureC: 41.2,
          cycleTimeSec: 11.6,
          pickSuccessRatePct: 95,
          availabilityPct: 97.5,
          testStatus: 'Pass',
        }),
      }),
      telemetry: [makeSample({ vacuumKpa: 69.8 })],
    })
    render(<TelemetryPanel />)
    expect(within(screen.getByTestId('kpi-vacuum')).getByText('69.8')).toBeInTheDocument()
    expect(within(screen.getByTestId('kpi-current')).getByText('1.23')).toBeInTheDocument()
    expect(within(screen.getByTestId('kpi-positioning')).getByText('7.5')).toBeInTheDocument()
    expect(within(screen.getByTestId('kpi-temperature')).getByText('41.2')).toBeInTheDocument()
    expect(within(screen.getByTestId('kpi-cycle')).getByText('11.6')).toBeInTheDocument()
    expect(within(screen.getByTestId('kpi-pick')).getByText('95')).toBeInTheDocument()
    expect(within(screen.getByTestId('kpi-availability')).getByText('97.5')).toBeInTheDocument()
    expect(within(screen.getByTestId('kpi-test')).getByText('Pass')).toBeInTheDocument()
    expect(screen.getByTestId('chart-vacuum')).toBeInTheDocument()
  })

  it('colours tiles by the backend thresholds: warning and fault', () => {
    const view = makeSnapshot({
      telemetry: makeSample({ positioningErrorUm: 30, visionResponseMs: 1500, motorCurrentA: 1.0 }),
    })
    useMachineStore.setState({ view, telemetry: [makeSample({ vacuumKpa: 52 })] })
    render(<TelemetryPanel />)
    expect(screen.getByTestId('kpi-positioning')).toHaveAttribute('data-status', 'Warning')
    expect(screen.getByTestId('kpi-vision')).toHaveAttribute('data-status', 'Fault')
    expect(screen.getByTestId('kpi-current')).toHaveAttribute('data-status', 'Normal')
    expect(screen.getByTestId('kpi-vacuum')).toHaveAttribute('data-status', 'Warning')
  })

  it('shows the last stable hold vacuum, not an idle zero', () => {
    useMachineStore.setState({
      view: makeSnapshot({ telemetry: makeSample({ vacuumKpa: 0, vacuumOn: false, vacuumStable: false }) }),
      telemetry: [
        makeSample({ vacuumKpa: 68.4, simTime: 5 }),
        makeSample({ vacuumKpa: 0, vacuumStable: false, simTime: 6 }),
      ],
    })
    render(<TelemetryPanel />)
    expect(within(screen.getByTestId('kpi-vacuum')).getByText('68.4')).toBeInTheDocument()
  })
})

describe('AlarmPanel', () => {
  it('shows an empty state when there are no alarms', () => {
    useMachineStore.setState({ view: makeSnapshot() })
    render(<AlarmPanel />)
    expect(screen.getByTestId('no-active-alarms')).toBeInTheDocument()
    expect(screen.getByTestId('active-alarm-count')).toHaveTextContent('0')
  })

  it('lists active alarms with severity, code, component and message, and cleared ones as history', () => {
    const active = makeAlarm({ id: 2, code: 'VAC_LEAK', severity: 'Fault', message: 'Vacuum leak: 38 kPa' })
    const cleared = makeAlarm({
      id: 1,
      active: false,
      clearedAt: '2026-01-01T08:00:30Z',
      clearReason: 'recovered',
    })
    useMachineStore.setState({
      view: makeSnapshot({ activeAlarms: [active] }),
      alarmHistory: [cleared, active],
    })
    render(<AlarmPanel />)
    const rows = screen.getAllByTestId('alarm-row')
    expect(rows).toHaveLength(2)
    expect(within(rows[0]).getByText('Fault')).toBeInTheDocument()
    expect(within(rows[0]).getByText('VAC_LEAK')).toBeInTheDocument()
    expect(within(rows[0]).getByText('Pick-and-place arm')).toBeInTheDocument()
    expect(within(rows[0]).getByText('Vacuum leak: 38 kPa')).toBeInTheDocument()
    expect(rows[1]).toHaveAttribute('data-active', 'false')
    expect(screen.getByText(/recovered/)).toBeInTheDocument()
  })
})

describe('Component status and inspector', () => {
  it('shows fault status, detail and active alarm for the selected component', () => {
    const alarm = makeAlarm({ code: 'VAC_LEAK', severity: 'Fault', message: 'Vacuum leak: 38 kPa' })
    useMachineStore.setState({
      view: withComponentStatus(
        makeSnapshot({
          activeAlarms: [alarm],
          counters: { processed: 4, passed: 3, failed: 1, dropped: 1, pickFailures: 3, purged: 0 },
        }),
        'PickArm',
        'Fault',
        'Vacuum leak',
      ),
      selected: 'PickArm',
      telemetry: [makeSample({ vacuumKpa: 38 })],
    })
    render(<ComponentInspector />)
    const panel = screen.getByTestId('component-inspector')
    expect(panel).toHaveAttribute('data-status', 'Fault')
    expect(within(panel).getByText('Pick-and-place arm')).toBeInTheDocument()
    expect(within(panel).getByText('38.0 kPa')).toBeInTheDocument()
    expect(within(panel).getByText('VAC_LEAK')).toBeInTheDocument()
  })

  it('camera preset buttons request a focus change and select the component', async () => {
    useMachineStore.setState({ view: makeSnapshot() })
    render(<ViewportOverlay />)
    await userEvent.click(screen.getByRole('button', { name: 'Socket' }))
    expect(useMachineStore.getState().focus.target).toBe('TestSocket')
    expect(useMachineStore.getState().selected).toBe('TestSocket')
    expect(screen.getByTestId('component-inspector')).toBeInTheDocument()
    await userEvent.click(screen.getByRole('button', { name: 'Overview' }))
    expect(useMachineStore.getState().selected).toBeNull()
  })

  it('shows state, step and counters in the viewport HUD', () => {
    useMachineStore.setState({
      view: makeSnapshot({
        state: 'Faulted',
        step: 'Halted: Picking tested device',
        counters: { processed: 7, passed: 6, failed: 1, dropped: 2, pickFailures: 3, purged: 0 },
      }),
    })
    render(<ViewportOverlay />)
    expect(screen.getByTestId('machine-state')).toHaveAttribute('data-state', 'Faulted')
    expect(screen.getByTestId('machine-step')).toHaveTextContent('Halted: Picking tested device')
    expect(within(screen.getByTestId('counters')).getByText('7')).toBeInTheDocument()
  })
})

describe('OperatorBar', () => {
  const stubFetch = (handler: (url: string, init?: RequestInit) => Response) => {
    const fn = vi.fn(async (url: string, init?: RequestInit) => handler(url, init))
    vi.stubGlobal('fetch', fn)
    return fn
  }
  const json = (body: unknown, status = 200) =>
    new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

  it('offers Start when stopped, disables fault injection and posts to the start endpoint', async () => {
    useMachineStore.setState({ view: makeSnapshot({ mode: 'Stopped', state: 'Idle' }) })
    const fetchMock = stubFetch(() => json(makeSnapshot({ mode: 'Running' })))
    render(<OperatorBar />)
    expect(screen.getByRole('button', { name: /Inject fault/ })).toBeDisabled()
    await userEvent.click(screen.getByRole('button', { name: /Start simulation/ }))
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/simulation/start',
      expect.objectContaining({ method: 'POST' }),
    )
  })

  it('injects the selected fault scenario and the recovery-failure option', async () => {
    useMachineStore.setState({ view: makeSnapshot() })
    const fetchMock = stubFetch(() => json(makeSnapshot()))
    render(<OperatorBar />)
    await userEvent.selectOptions(screen.getByLabelText('Fault scenario'), 'AxisDrift')
    await userEvent.click(screen.getByLabelText(/first recovery fails/))
    await userEvent.click(screen.getByRole('button', { name: /Inject fault/ }))
    const [url, init] = fetchMock.mock.calls[0]
    expect(url).toBe('/api/faults/inject')
    expect(JSON.parse((init as RequestInit).body as string)).toEqual({
      type: 'AxisDrift',
      recoveryFailsOnce: true,
    })
  })

  it('blocks injecting a second fault and blocks withdrawing a fault from a faulted machine', () => {
    useMachineStore.setState({
      view: makeSnapshot({
        state: 'Faulted',
        injectedFault: { type: 'VacuumLeak', injectedAtSimTime: 5, recoveryFailsOnce: false },
      }),
    })
    render(<OperatorBar />)
    expect(screen.getByRole('button', { name: /Inject fault/ })).toBeDisabled()
    expect(screen.getByRole('button', { name: /Withdraw fault/ })).toBeDisabled()
    expect(screen.getByTestId('injected-chip')).toHaveTextContent('VacuumLeak')
  })

  it('allows withdrawing an injected scenario that has not faulted the machine yet', () => {
    useMachineStore.setState({
      view: makeSnapshot({
        injectedFault: { type: 'VacuumLeak', injectedAtSimTime: 5, recoveryFailsOnce: false },
      }),
    })
    render(<OperatorBar />)
    expect(screen.getByRole('button', { name: /Withdraw fault/ })).toBeEnabled()
  })

  it('shows the server error when a command is rejected', async () => {
    useMachineStore.setState({ view: makeSnapshot({ mode: 'Stopped', state: 'Idle' }) })
    stubFetch(() =>
      json(
        {
          status: 409,
          title: 'Conflict',
          detail: 'The simulation is already running.',
          code: 'already_running',
        },
        409,
      ),
    )
    render(<OperatorBar />)
    await userEvent.click(screen.getByRole('button', { name: /Start simulation/ }))
    expect(await screen.findByTestId('command-error')).toHaveTextContent('The simulation is already running.')
  })

  it('switches between Pause and Resume with the simulation mode', () => {
    useMachineStore.setState({ view: makeSnapshot({ mode: 'Paused' }) })
    const { rerender } = render(<OperatorBar />)
    expect(screen.getByRole('button', { name: /Resume/ })).toBeInTheDocument()
    useMachineStore.setState({ view: makeSnapshot({ mode: 'Running' }) })
    rerender(<OperatorBar />)
    expect(screen.getByRole('button', { name: 'Pause' })).toBeInTheDocument()
  })
})

describe('yield KPI', () => {
  it('shows a dash until a device has been sorted, then the pass share', async () => {
    const { yieldLabel } = await import('./ViewportOverlay')
    expect(yieldLabel(0, 0)).toBe('—')
    expect(yieldLabel(3, 1)).toBe('75%')
    expect(yieldLabel(0, 4)).toBe('0%')
  })
})

describe('Alarm monitoring', () => {
  it('lists faults before warnings and labels each alarm Active or Cleared', () => {
    const warn = makeAlarm({ id: 3, code: 'VAC_LOW', severity: 'Warning', raisedAt: '2026-01-01T08:00:09Z' })
    const fault = makeAlarm({ id: 4, code: 'VAC_LEAK', severity: 'Fault', raisedAt: '2026-01-01T08:00:01Z' })
    const old = makeAlarm({
      id: 1,
      code: 'PICK_FAIL',
      active: false,
      clearedAt: '2026-01-01T08:00:30Z',
      clearReason: 'recovered',
    })
    useMachineStore.setState({
      view: makeSnapshot({ activeAlarms: [warn, fault] }),
      alarmHistory: [old, warn, fault],
    })
    render(<AlarmPanel />)

    const rows = screen.getAllByTestId('alarm-row')
    expect(rows.map((r) => r.getAttribute('data-code'))).toEqual(['VAC_LEAK', 'VAC_LOW', 'PICK_FAIL'])
    expect(within(rows[0]).getByTestId('alarm-state')).toHaveTextContent('Active')
    expect(within(rows[2]).getByTestId('alarm-state')).toHaveTextContent('Cleared')
    expect(screen.getByTestId('alarm-summary')).toHaveTextContent('1 fault · 1 warning')
  })

  it('shows the server wall-clock time the alarm was raised and keeps simulated time as a separate, labelled value', () => {
    const a = makeAlarm({ raisedAt: '2026-01-01T08:15:30Z', raisedAtSimTime: 612 })
    useMachineStore.setState({ view: makeSnapshot({ activeAlarms: [a] }), alarmHistory: [a] })
    render(<AlarmPanel />)

    const row = screen.getByTestId('alarm-row')
    expect(row.querySelector('time')).toHaveAttribute('datetime', '2026-01-01T08:15:30Z')
    expect(within(row).getByTestId('alarm-sim')).toHaveTextContent('sim 612 s')
    expect(within(row).getByTestId('alarm-sim')).toHaveAttribute(
      'title',
      expect.stringContaining('not a clock time'),
    )
  })

  it('prioritise never mutates its input and keeps newest first within a severity', () => {
    const a = makeAlarm({ id: 1, severity: 'Warning', raisedAt: '2026-01-01T08:00:01Z' })
    const b = makeAlarm({ id: 2, severity: 'Warning', raisedAt: '2026-01-01T08:00:05Z' })
    const input = [a, b]
    expect(prioritise(input).map((x) => x.id)).toEqual([2, 1])
    expect(input.map((x) => x.id)).toEqual([1, 2])
  })
})

describe('Station health', () => {
  it('shows the worst status of each station from the snapshot and focuses the failing component on click', async () => {
    const { StationHealth } = await import('./StationHealth')
    useMachineStore.setState({
      view: withComponentStatus(makeSnapshot({}), 'PickArm', 'Fault', 'Vacuum leak'),
    })
    render(<StationHealth />)

    expect(screen.getAllByRole('button')).toHaveLength(5)
    expect(screen.getByTestId('station-pick')).toHaveAttribute('data-status', 'Fault')
    expect(screen.getByTestId('station-tray')).toHaveAttribute('data-status', 'Normal')
    expect(screen.getByTestId('station-socket')).toHaveAttribute('data-status', 'Normal')

    await userEvent.click(screen.getByTestId('station-pick'))
    expect(useMachineStore.getState().focus.target).toBe('PickArm')
  })

  it('rolls several components into one station and picks the worst', async () => {
    const { STATIONS, stationStatus } = await import('./StationHealth')
    const sort = STATIONS.find((s) => s.key === 'sort')!
    const r = stationStatus(sort, [
      { id: 'SortGate', status: 'Warning', detail: 'slow' },
      { id: 'PassBin', status: 'Fault', detail: 'full' },
      { id: 'FailBin', status: 'Normal', detail: null },
    ])
    expect(r).toEqual({ status: 'Fault', worst: 'PassBin', detail: 'full' })
  })
})

describe('Telemetry charts without data', () => {
  it('explain why they are empty instead of showing a blank graph, and keep their unit case', () => {
    useMachineStore.setState({ view: makeSnapshot({ mode: 'Stopped' }), telemetry: [], config: CONFIG })
    render(<TelemetryPanel />)

    expect(screen.getByTestId('chart-empty-positioning')).toHaveTextContent(
      'Start the simulation to collect telemetry.',
    )
    expect(screen.getAllByText('µm').length).toBeGreaterThan(0) // not shouted as "MM"
  })
})
