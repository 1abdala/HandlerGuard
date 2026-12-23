import { useEffect } from 'react'
import { api } from '../services/api'
import { HubEvents } from '../services/hubEvents'
import { machineApi } from '../services/machineApi'
import { MachineHubClient, type HubFactory } from '../services/hubClient'
import { useAppStore } from '../store/appStore'
import { setLatestSnapshot } from '../store/liveState'
import { useAgentStore } from '../store/agentStore'
import { useIncidentStore } from '../store/incidentStore'
import { useMachineStore } from '../store/machineStore'
import { diagnosticsApi } from '../services/diagnosticsApi'
import type { AgentStep, Incident, Investigation, RecoveryProposal } from '../types/diagnostics'
import type { MachineEvent, MachineSnapshot } from '../types/machine'

const VIEW_THROTTLE_MS = 250

/**
 * Opens the SignalR connection, loads backend health and bootstraps machine data. Mounted once at the app root.
 * `factory` exists so tests can supply a fake hub.
 */
export function useBackendLink(factory?: HubFactory): void {
  useEffect(() => {
    const app = useAppStore.getState()
    const machine = useMachineStore.getState()
    const agent = useAgentStore.getState()
    const incidents = useIncidentStore.getState()
    let lastFlush = 0
    let pending: MachineSnapshot | null = null
    let flushTimer: ReturnType<typeof setTimeout> | undefined
    let alarmTimer: ReturnType<typeof setTimeout> | undefined
    let cancelled = false

    const flush = () => {
      flushTimer = undefined
      if (pending) {
        machine.setView(pending)
        pending = null
        lastFlush = Date.now()
      }
    }

    let lastSession: number | null = null
    const onSnapshot = (snapshot: MachineSnapshot) => {
      // A new machine session (reset / restart) invalidates the previous diagnosis and its proposals.
      if (lastSession !== null && snapshot.sessionNumber !== lastSession) {
        agent.setInvestigation(null)
        machine.setAlarmHistory([])
        machine.setEvents([])
        void diagnosticsApi
          .proposals()
          .then((p) => !cancelled && agent.setProposals(p))
          .catch(() => undefined)
        agent.touchHistory()
      }
      lastSession = snapshot.sessionNumber
      setLatestSnapshot(snapshot)
      pending = snapshot
      const wait = VIEW_THROTTLE_MS - (Date.now() - lastFlush)
      if (wait <= 0) flush()
      else flushTimer ??= setTimeout(flush, wait)
    }

    const refreshAlarms = () => {
      clearTimeout(alarmTimer)
      alarmTimer = setTimeout(() => {
        machineApi
          .alarms()
          .then((a) => !cancelled && machine.setAlarmHistory(a))
          .catch(() => undefined)
      }, 150)
    }

    const bootstrap = () => {
      void Promise.allSettled([
        machineApi.config().then((c) => !cancelled && machine.setConfig(c)),
        machineApi.faultCatalog().then((c) => !cancelled && machine.setFaultCatalog(c)),
        machineApi.telemetry().then((t) => !cancelled && machine.setTelemetry(t)),
        machineApi.alarms().then((a) => !cancelled && machine.setAlarmHistory(a)),
        machineApi.events().then((e) => !cancelled && machine.setEvents(e)),
        diagnosticsApi.status().then((st) => !cancelled && agent.setStatus(st)),
        diagnosticsApi.proposals().then((p) => !cancelled && agent.setProposals(p)),
        // After a reconnect/backend restart the previous run may be gone: show what the server has, or nothing.
        diagnosticsApi.incidents().then((i) => !cancelled && incidents.setIncidents(i)),
        diagnosticsApi.monitorStatus().then((m) => !cancelled && incidents.setMonitor(m)),
        diagnosticsApi.latest().then((i) => !cancelled && agent.setInvestigation(i ?? null)),
      ])
    }

    const client = new MachineHubClient(
      '/hubs/machine',
      (state) => {
        app.setConnection(state)
        if (state === 'connected') bootstrap()
      },
      factory,
    )
    client.on<MachineSnapshot>(HubEvents.Snapshot, onSnapshot)
    client.on<MachineEvent>(HubEvents.MachineEvent, (e) => machine.pushEvent(e))
    client.on<unknown>(HubEvents.AlarmsChanged, refreshAlarms)
    client.on<{ investigationId: string; step: AgentStep }>(HubEvents.AgentProgress, (p) =>
      agent.pushStep(p.investigationId, p.step),
    )
    client.on<Investigation>(HubEvents.ReportReady, (i) => {
      agent.setInvestigation(i)
      agent.touchHistory()
    })
    client.on<RecoveryProposal>(HubEvents.RecoveryUpdated, (p) => agent.upsertProposal(p))
    client.on<Incident>(HubEvents.IncidentUpdated, (i) => incidents.upsert(i))
    void client.start()

    const loadHealth = () =>
      api
        .health()
        .then((h) => !cancelled && app.setHealth(h))
        .catch((e: Error) => !cancelled && app.setHealthError(e.message))
    void loadHealth()
    const poll = setInterval(() => void loadHealth(), 10000)

    return () => {
      cancelled = true
      clearInterval(poll)
      clearTimeout(flushTimer)
      clearTimeout(alarmTimer)
      void client.stop()
    }
  }, [factory])
}
