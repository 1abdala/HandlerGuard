import { ConnectionBadge } from './components/ConnectionBadge'
import { useBackendLink } from './hooks/useBackendLink'
import type { HubFactory } from './services/hubClient'
import { useAppStore } from './store/appStore'

export default function App({ hubFactory }: { hubFactory?: HubFactory }) {
  useBackendLink(hubFactory)
  const connection = useAppStore((s) => s.connection)
  const health = useAppStore((s) => s.health)
  const healthError = useAppStore((s) => s.healthError)

  return (
    <div className="app-shell">
      <header className="app-header">
        <div className="brand">
          <span className="brand-mark" aria-hidden />
          <h1>HandlerGuard</h1>
          <span className="brand-sub">Test Handler Digital Twin</span>
        </div>
        <ConnectionBadge state={connection} />
      </header>
      <main className="app-main">
        {healthError && (
          <p className="banner banner-error" role="alert">
            {healthError}
          </p>
        )}
        {health && (
          <p className="muted">
            Backend {health.version} · database {health.database ? 'ok' : 'unavailable'} · LLM{' '}
            {health.llmConfigured ? 'configured' : 'not configured (deterministic mode)'}
          </p>
        )}
      </main>
    </div>
  )
}
