import { act, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { useAppStore } from '../store/appStore'
import { getLatestSnapshot, resetLiveState } from '../store/liveState'
import { useMachineStore } from '../store/machineStore'
import { CONFIG, makeSnapshot } from '../test/fixtures'
import { MachineHubClient, type HubLike } from '../services/hubClient'

class FakeHub implements HubLike {
  state = 'Disconnected'
  handlers = new Map<string, (...a: never[]) => void>()
  reconnecting = () => {}
  reconnected = () => {}
  closed = () => {}
  startError: Error | null = null
  starts = 0
  on(e: string, h: (...a: never[]) => void) {
    this.handlers.set(e, h)
  }
  off(e: string) {
    this.handlers.delete(e)
  }
  async start() {
    this.starts++
    if (this.startError) throw this.startError
  }
  async stop() {}
  onreconnecting(cb: () => void) {
    this.reconnecting = cb
  }
  onreconnected(cb: () => void) {
    this.reconnected = cb
  }
  onclose(cb: () => void) {
    this.closed = cb
  }
}

describe('MachineHubClient', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('reports connecting then connected on a successful start', async () => {
    const hub = new FakeHub()
    const states: string[] = []
    const client = new MachineHubClient(
      '/hubs/machine',
      (s) => states.push(s),
      () => hub,
    )
    await client.start()
    expect(states).toEqual(['connecting', 'connected'])
  })

  it('reports reconnecting/connected transitions from the SignalR connection', async () => {
    const hub = new FakeHub()
    const states: string[] = []
    const client = new MachineHubClient(
      '/x',
      (s) => states.push(s),
      () => hub,
    )
    await client.start()
    hub.reconnecting()
    hub.reconnected()
    expect(states.slice(-2)).toEqual(['reconnecting', 'connected'])
  })

  it('retries the initial connection when the backend is down', async () => {
    const hub = new FakeHub()
    hub.startError = new Error('refused')
    const states: string[] = []
    const client = new MachineHubClient(
      '/x',
      (s) => states.push(s),
      () => hub,
    )
    await client.start()
    expect(states.at(-1)).toBe('disconnected')
    hub.startError = null
    await vi.advanceTimersByTimeAsync(3100)
    expect(hub.starts).toBe(2)
    expect(states.at(-1)).toBe('connected')
  })

  it('does not retry after stop()', async () => {
    const hub = new FakeHub()
    hub.startError = new Error('refused')
    const client = new MachineHubClient(
      '/x',
      () => {},
      () => hub,
    )
    await client.start()
    await client.stop()
    await vi.advanceTimersByTimeAsync(10000)
    expect(hub.starts).toBe(1)
  })
})

describe('App backend link', () => {
  beforeEach(() => {
    useAppStore.setState({ connection: 'connecting', health: null, healthError: null })
    useMachineStore.setState({ view: null, telemetry: [], alarmHistory: [], events: [], selected: null })
    resetLiveState()
  })
  afterEach(() => vi.unstubAllGlobals())

  const health = (over: Record<string, unknown> = {}) => ({
    status: 'ok',
    version: '1.2.3',
    serverTime: new Date().toISOString(),
    database: true,
    llmConfigured: false,
    ...over,
  })
  const stubApi = (healthBody: unknown = health()) =>
    vi.stubGlobal(
      'fetch',
      vi.fn(async (url: string) => {
        if (url.includes('/api/health')) return new Response(JSON.stringify(healthBody), { status: 200 })
        if (url.includes('/machine/config')) return new Response(JSON.stringify(CONFIG), { status: 200 })
        if (
          url.includes('/api/faults/catalog') ||
          url.includes('/api/telemetry') ||
          url.includes('/api/alarms') ||
          url.includes('/api/events')
        )
          return new Response('[]', { status: 200 })
        return new Response('{}', { status: 404 })
      }),
    )

  it('shows backend health and the deterministic-diagnostics mode when no LLM is configured', async () => {
    stubApi()
    render(<App hubFactory={() => new FakeHub()} hideScene />)
    const chip = await screen.findByTestId('llm-chip')
    expect(chip).toHaveTextContent('Deterministic diagnostics')
    expect(chip).toHaveAttribute('title', expect.stringContaining('1.2.3'))
  })

  it('flags an unavailable database', async () => {
    stubApi(health({ database: false, status: 'degraded' }))
    render(<App hubFactory={() => new FakeHub()} hideScene />)
    expect(await screen.findByText('Database unavailable')).toBeInTheDocument()
  })

  it('shows an error banner when the backend is unreachable', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => {
        throw new TypeError('fetch failed')
      }),
    )
    render(<App hubFactory={() => new FakeHub()} hideScene />)
    expect(await screen.findByTestId('health-error')).toHaveTextContent(
      /Cannot reach the HandlerGuard backend/,
    )
  })

  it('renders machine state pushed over SignalR and bootstraps data when connected', async () => {
    stubApi()
    const hub = new FakeHub()
    render(<App hubFactory={() => hub} hideScene />)
    await waitFor(() => expect(hub.handlers.has('snapshot')).toBe(true))

    act(() => {
      ;(hub.handlers.get('snapshot') as unknown as (s: unknown) => void)(
        makeSnapshot({ state: 'Testing', step: 'Electrical test' }),
      )
    })

    expect(await screen.findByTestId('machine-state')).toHaveAttribute('data-state', 'Testing')
    expect(screen.getByTestId('machine-step')).toHaveTextContent('Electrical test')
    await waitFor(() => expect(useMachineStore.getState().config).not.toBeNull())
    expect(getLatestSnapshot()?.state).toBe('Testing')
  })

  it('appends machine events pushed over SignalR to the event log', async () => {
    stubApi()
    const hub = new FakeHub()
    render(<App hubFactory={() => hub} hideScene />)
    await waitFor(() => expect(hub.handlers.has('machineEvent')).toBe(true))
    act(() => {
      ;(hub.handlers.get('machineEvent') as unknown as (e: unknown) => void)({
        id: 9,
        simTime: 3,
        timestamp: '2026-01-01T08:00:03Z',
        type: 'AlarmRaised',
        message: 'VAC_LOW raised',
        state: 'Moving',
        component: 'PickArm',
        code: 'VAC_LOW',
      })
    })
    await userEvent.click(screen.getByRole('tab', { name: /Events/ }))
    expect(await screen.findByText('VAC_LOW raised')).toBeInTheDocument()
  })

  it('reflects reconnecting and disconnected connection states in the header', async () => {
    stubApi()
    const hub = new FakeHub()
    render(<App hubFactory={() => hub} hideScene />)
    await waitFor(() =>
      expect(screen.getByRole('status', { name: /Connection/ })).toHaveAccessibleName(/Live/),
    )
    act(() => hub.reconnecting())
    expect(screen.getByRole('status', { name: /Connection/ })).toHaveAccessibleName(/Reconnecting/)
    act(() => hub.reconnected())
    expect(screen.getByRole('status', { name: /Connection/ })).toHaveAccessibleName(/Live/)
    act(() => hub.closed())
    expect(screen.getByRole('status', { name: /Connection/ })).toHaveAccessibleName(/Offline/)
  })

  it('warns that the display is stale and disables every command while the connection is down', async () => {
    stubApi()
    const hub = new FakeHub()
    render(<App hubFactory={() => hub} hideScene />)
    await waitFor(() =>
      expect(screen.getByRole('status', { name: /Connection/ })).toHaveAccessibleName(/Live/),
    )
    expect(screen.queryByTestId('offline-banner')).not.toBeInTheDocument()
    act(() => {
      ;(hub.handlers.get('snapshot') as unknown as (s: unknown) => void)(makeSnapshot({ state: 'Moving' }))
    })
    await screen.findByRole('button', { name: /Reset/ })

    act(() => hub.closed())

    expect(await screen.findByTestId('offline-banner')).toHaveTextContent(/last known state/)
    expect(screen.getByTestId('offline-banner')).toHaveTextContent(/Controls are disabled/)
    expect(screen.getByRole('button', { name: /Reset/ })).toBeDisabled()
    act(() => hub.reconnected())
    await waitFor(() => expect(screen.queryByTestId('offline-banner')).not.toBeInTheDocument())
  })

  it('supports keyboard navigation between tabs (arrow keys, Home, End) with roving tabindex', async () => {
    stubApi()
    render(<App hubFactory={() => new FakeHub()} hideScene />)
    const tabs = () => screen.getAllByRole('tab')
    tabs()[0].focus()

    await userEvent.keyboard('{ArrowRight}')
    expect(tabs()[1]).toHaveAttribute('aria-selected', 'true')
    expect(tabs()[1]).toHaveFocus()
    expect(tabs()[0]).toHaveAttribute('tabindex', '-1')
    await userEvent.keyboard('{End}')
    expect(tabs()[tabs().length - 1]).toHaveAttribute('aria-selected', 'true')
    await userEvent.keyboard('{ArrowRight}')
    expect(tabs()[0]).toHaveAttribute('aria-selected', 'true')
    await userEvent.keyboard('{ArrowLeft}')
    expect(tabs()[tabs().length - 1]).toHaveAttribute('aria-selected', 'true')
    expect(screen.getByRole('tabpanel')).toHaveAttribute('aria-labelledby', tabs()[tabs().length - 1].id)
  })
})
