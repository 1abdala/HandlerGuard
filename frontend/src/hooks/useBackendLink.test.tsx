import { render, screen, waitFor } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../App'
import { useAppStore } from '../store/appStore'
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
  })
  afterEach(() => vi.unstubAllGlobals())

  it('shows health information returned by the API', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(
        async () =>
          new Response(
            JSON.stringify({
              status: 'ok',
              version: '1.2.3',
              serverTime: new Date().toISOString(),
              database: true,
              llmConfigured: false,
            }),
            { status: 200 },
          ),
      ),
    )
    render(<App hubFactory={() => new FakeHub()} />)
    await waitFor(() => expect(screen.getByText(/Backend 1.2.3/)).toBeInTheDocument())
    expect(screen.getByText(/not configured \(deterministic mode\)/)).toBeInTheDocument()
  })

  it('shows an error banner when the backend is unreachable', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn(async () => {
        throw new TypeError('fetch failed')
      }),
    )
    render(<App hubFactory={() => new FakeHub()} />)
    expect(await screen.findByRole('alert')).toHaveTextContent(/Cannot reach the HandlerGuard backend/)
  })
})
