import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr'
import type { ConnectionState } from '../types/api'

/** The slice of the SignalR HubConnection we use; lets tests inject a fake. */
export interface HubLike {
  readonly state: HubConnectionState | string
  on(event: string, handler: (...args: never[]) => void): void
  off(event: string, handler?: (...args: never[]) => void): void
  start(): Promise<void>
  stop(): Promise<void>
  onreconnecting(cb: () => void): void
  onreconnected(cb: () => void): void
  onclose(cb: () => void): void
}

export type HubFactory = (url: string) => HubLike

export const defaultHubFactory: HubFactory = (url) =>
  new HubConnectionBuilder()
    .withUrl(url)
    // 0, 1, 2, 5, 10 s then every 10 s: the backend may be restarting.
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: (c) => [0, 1000, 2000, 5000][c.previousRetryCount] ?? 10000,
    })
    .configureLogging(LogLevel.Warning)
    .build() as unknown as HubLike

type Handler = (payload: never) => void

/**
 * Wraps one SignalR connection: reports connection state, retries the *initial* connect (SignalR only
 * auto-reconnects after a successful start) and fans server events out to subscribers.
 */
export class MachineHubClient {
  private readonly hub: HubLike
  private stopped = false
  private retryTimer: ReturnType<typeof setTimeout> | undefined

  private readonly onState: (state: ConnectionState) => void

  constructor(
    url: string,
    onState: (state: ConnectionState) => void,
    factory: HubFactory = defaultHubFactory,
  ) {
    this.onState = onState
    this.hub = factory(url)
    // The server greets every client; register a no-op so SignalR does not log a missing-method warning.
    this.hub.on('connected', () => {})
    this.hub.onreconnecting(() => this.onState('reconnecting'))
    this.hub.onreconnected(() => this.onState('connected'))
    this.hub.onclose(() => {
      if (!this.stopped) {
        this.onState('disconnected')
        this.scheduleRetry()
      }
    })
  }

  on<T>(event: string, handler: (payload: T) => void): void {
    this.hub.on(event, handler as Handler)
  }

  async start(): Promise<void> {
    this.stopped = false
    this.onState('connecting')
    try {
      await this.hub.start()
      this.onState('connected')
    } catch {
      this.onState('disconnected')
      this.scheduleRetry()
    }
  }

  async stop(): Promise<void> {
    this.stopped = true
    clearTimeout(this.retryTimer)
    await this.hub.stop()
    this.onState('disconnected')
  }

  private scheduleRetry(): void {
    clearTimeout(this.retryTimer)
    if (this.stopped) return
    this.retryTimer = setTimeout(() => void this.start(), 3000)
  }
}
