import { Suspense, lazy, useEffect, useRef, useState, type KeyboardEvent } from 'react'
import { ConnectionBadge } from './components/ConnectionBadge'
import { WebGLGuard } from './components/WebGLGuard'
import { useBackendLink } from './hooks/useBackendLink'
import { AlarmPanel } from './panels/AlarmPanel'
import { DiagnosisPanel } from './panels/DiagnosisPanel'
import { EventLog } from './panels/EventLog'
import { HistoryPanel } from './panels/HistoryPanel'
import { IncidentsPanel } from './panels/IncidentsPanel'
import { OperatorBar } from './panels/OperatorBar'
import { TelemetryPanel } from './panels/TelemetryPanel'
import { ViewportOverlay } from './panels/ViewportOverlay'
import type { HubFactory } from './services/hubClient'
import { useAppStore } from './store/appStore'
import { useAgentStore } from './store/agentStore'
import { useIncidentStore } from './store/incidentStore'
import { useMachineStore } from './store/machineStore'

// The 3D scene (three.js, ~1 MB) is loaded on demand so the dashboard shell paints first.
const HandlerScene = lazy(() => import('./scenes/HandlerScene').then((m) => ({ default: m.HandlerScene })))

type Tab = 'telemetry' | 'alarms' | 'diagnosis' | 'incidents' | 'history' | 'events'

const TABS: Array<{ id: Tab; label: string }> = [
  { id: 'telemetry', label: 'Telemetry' },
  { id: 'alarms', label: 'Alarms' },
  { id: 'diagnosis', label: 'Diagnosis' },
  { id: 'incidents', label: 'Incidents' },
  { id: 'history', label: 'History' },
  { id: 'events', label: 'Events' },
]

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
  const openIncidents = useIncidentStore((s) => s.incidents.filter((i) => i.status === 'Open').length)
  const lastSimTime = useMachineStore((s) => s.view?.simTime)
  const machineState = useMachineStore((s) => s.view?.state)
  const [tab, setTab] = useState<Tab>('telemetry')

  // Arrow keys / Home / End move between tabs (WAI-ARIA tabs pattern).
  const onTabKeys = (e: KeyboardEvent<HTMLDivElement>) => {
    const i = TABS.findIndex((t) => t.id === tab)
    const next =
      e.key === 'ArrowRight'
        ? (i + 1) % TABS.length
        : e.key === 'ArrowLeft'
          ? (i + TABS.length - 1) % TABS.length
          : e.key === 'Home'
            ? 0
            : e.key === 'End'
              ? TABS.length - 1
              : -1
    if (next < 0) return
    e.preventDefault()
    setTab(TABS[next].id)
    document.getElementById(`tab-${TABS[next].id}`)?.focus()
  }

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
              title={`Backend ${health.version} · ${health.llmConfigured ? 'an LLM endpoint is configured; each report states whether the model was actually used' : 'no LLM configured: diagnosis uses deterministic rules only'}`}
              data-testid="llm-chip"
            >
              {health.llmConfigured ? 'LLM configured' : 'Deterministic diagnostics'}
            </span>
          )}
          {health && !health.database && <span className="chip chip-fault">Database unavailable</span>}
          <ConnectionBadge state={connection} />
        </div>
      </header>
      {connection !== 'connected' && (
        <p className="banner banner-warn" role="alert" data-testid="offline-banner">
          {connection === 'connecting'
            ? 'Connecting to the backend…'
            : `Connection to the backend lost (${connection}). The display shows the last known state${lastSimTime === undefined ? '' : ` (simulated time ${lastSimTime.toFixed(1)} s)`}, which may be out of date. Controls are disabled until it is back.`}
        </p>
      )}
      {/* Screen-reader announcement of the machine state; the visual pill is not a live region. */}
      <div className="sr-only" aria-live="polite" role="status" data-testid="state-announcer">
        {machineState ? `Machine state: ${machineState}` : ''}
      </div>
      {healthError && (
        <p className="banner banner-error" role="alert" data-testid="health-error">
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
          <div className="tabs" role="tablist" aria-label="Monitoring views" onKeyDown={onTabKeys}>
            {TABS.map((t) => (
              <button
                key={t.id}
                role="tab"
                id={`tab-${t.id}`}
                aria-selected={tab === t.id}
                aria-controls="tab-panel"
                tabIndex={tab === t.id ? 0 : -1}
                className={tab === t.id ? 'tab-on' : ''}
                onClick={() => setTab(t.id)}
                data-testid={
                  t.id === 'diagnosis' || t.id === 'incidents' || t.id === 'history'
                    ? `tab-${t.id}`
                    : undefined
                }
              >
                {t.label}
                {t.id === 'alarms' && alarmCount > 0 && (
                  <span className={`badge ${faulted ? 'badge-fault' : 'badge-warn'}`}>{alarmCount}</span>
                )}
                {t.id === 'incidents' && openIncidents > 0 && (
                  <span className="badge badge-warn" aria-label={`${openIncidents} open`}>
                    {openIncidents}
                  </span>
                )}
                {t.id === 'diagnosis' && pendingProposals > 0 && (
                  <span className="badge badge-warn" aria-label={`${pendingProposals} awaiting approval`}>
                    {pendingProposals}
                  </span>
                )}
              </button>
            ))}
          </div>
          <div className="tab-body" id="tab-panel" role="tabpanel" aria-labelledby={`tab-${tab}`}>
            {tab === 'telemetry' && <TelemetryPanel />}
            {tab === 'alarms' && <AlarmPanel />}
            {tab === 'diagnosis' && <DiagnosisPanel />}
            {tab === 'incidents' && <IncidentsPanel onReview={() => setTab('diagnosis')} />}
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
