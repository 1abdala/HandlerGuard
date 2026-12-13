import { Suspense, lazy, useEffect, useRef, useState } from 'react'
import { ConnectionBadge } from './components/ConnectionBadge'
import { WebGLGuard } from './components/WebGLGuard'
import { useBackendLink } from './hooks/useBackendLink'
import { AlarmPanel } from './panels/AlarmPanel'
import { DiagnosisPanel } from './panels/DiagnosisPanel'
import { EventLog } from './panels/EventLog'
import { HistoryPanel } from './panels/HistoryPanel'
import { OperatorBar } from './panels/OperatorBar'
import { TelemetryPanel } from './panels/TelemetryPanel'
import { ViewportOverlay } from './panels/ViewportOverlay'
import type { HubFactory } from './services/hubClient'
import { useAppStore } from './store/appStore'
import { useAgentStore } from './store/agentStore'
import { useMachineStore } from './store/machineStore'

// The 3D scene (three.js, ~1 MB) is loaded on demand so the dashboard shell paints first.
const HandlerScene = lazy(() => import('./scenes/HandlerScene').then((m) => ({ default: m.HandlerScene })))

type Tab = 'telemetry' | 'alarms' | 'diagnosis' | 'history' | 'events'

export default function App({
  hubFactory,
  hideScene = false,
}: {
  hubFactory?: HubFactory
  hideScene?: boolean
}) {
  useBackendLink(hubFactory)
  const connection = useAppStore((s) => s.connection)
  const health = useAppStore((s) => s.health)
  const healthError = useAppStore((s) => s.healthError)
  const alarmCount = useMachineStore((s) => s.view?.activeAlarms.length ?? 0)
  const faulted = useMachineStore((s) => s.view?.state === 'Faulted')
  const pendingProposals = useAgentStore((s) => s.proposals.filter((p) => p.status === 'Pending').length)
  const [tab, setTab] = useState<Tab>('telemetry')

  // Bring the diagnosis tab forward the moment the machine faults, so the operator sees what to do next.
  const wasFaulted = useRef(false)
  useEffect(() => {
    if (faulted && !wasFaulted.current) setTab('diagnosis')
    wasFaulted.current = faulted
  }, [faulted])

  return (
    <div className="app-shell">
      <header className="app-header">
        <div className="brand">
          <span className="brand-mark" aria-hidden />
          <h1>HandlerGuard</h1>
          <span className="brand-sub">Test Handler Digital Twin</span>
        </div>
        <div className="header-right">
          {health && (
            <span
              className={`chip ${health.llmConfigured ? 'chip-ok' : ''}`}
              title={`Backend ${health.version} · diagnostic reasoning mode`}
              data-testid="llm-chip"
            >
              {health.llmConfigured ? 'LLM-assisted diagnostics' : 'Deterministic diagnostics'}
            </span>
          )}
          {health && !health.database && <span className="chip chip-fault">Database unavailable</span>}
          <ConnectionBadge state={connection} />
        </div>
      </header>
      {healthError && (
        <p className="banner banner-error" role="alert">
          {healthError}
        </p>
      )}
      <main className="workspace">
        <section className="viewport" aria-label="Equipment view">
          {!hideScene && (
            <WebGLGuard>
              <Suspense
                fallback={
                  <p className="empty scene-loading" data-testid="scene-loading">
                    Loading 3D view…
                  </p>
                }
              >
                <HandlerScene />
              </Suspense>
            </WebGLGuard>
          )}
          <ViewportOverlay />
        </section>
        <aside className="side" aria-label="Monitoring panels">
          <div className="tabs" role="tablist">
            <button
              role="tab"
              aria-selected={tab === 'telemetry'}
              className={tab === 'telemetry' ? 'tab-on' : ''}
              onClick={() => setTab('telemetry')}
            >
              Telemetry
            </button>
            <button
              role="tab"
              aria-selected={tab === 'alarms'}
              className={tab === 'alarms' ? 'tab-on' : ''}
              onClick={() => setTab('alarms')}
            >
              Alarms{' '}
              {alarmCount > 0 && (
                <span className={`badge ${faulted ? 'badge-fault' : 'badge-warn'}`}>{alarmCount}</span>
              )}
            </button>
            <button
              role="tab"
              aria-selected={tab === 'diagnosis'}
              className={tab === 'diagnosis' ? 'tab-on' : ''}
              onClick={() => setTab('diagnosis')}
              data-testid="tab-diagnosis"
            >
              Diagnosis {pendingProposals > 0 && <span className="badge badge-warn">{pendingProposals}</span>}
            </button>
            <button
              role="tab"
              aria-selected={tab === 'history'}
              className={tab === 'history' ? 'tab-on' : ''}
              onClick={() => setTab('history')}
              data-testid="tab-history"
            >
              History
            </button>
            <button
              role="tab"
              aria-selected={tab === 'events'}
              className={tab === 'events' ? 'tab-on' : ''}
              onClick={() => setTab('events')}
            >
              Events
            </button>
          </div>
          <div className="tab-body">
            {tab === 'telemetry' && <TelemetryPanel />}
            {tab === 'alarms' && <AlarmPanel />}
            {tab === 'diagnosis' && <DiagnosisPanel />}
            {tab === 'history' && <HistoryPanel />}
            {tab === 'events' && <EventLog />}
          </div>
        </aside>
        <section className="operator" aria-label="Operator panel">
          <OperatorBar />
        </section>
      </main>
    </div>
  )
}
