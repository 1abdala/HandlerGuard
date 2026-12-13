import type { ConnectionState } from '../types/api'

const LABELS: Record<ConnectionState, string> = {
  connecting: 'Connecting…',
  connected: 'Live',
  reconnecting: 'Reconnecting…',
  disconnected: 'Offline',
}

export function ConnectionBadge({ state }: { state: ConnectionState }) {
  return (
    <span className={`conn-badge conn-${state}`} role="status" aria-label={`Connection: ${LABELS[state]}`}>
      <span className="conn-dot" aria-hidden />
      {LABELS[state]}
    </span>
  )
}
