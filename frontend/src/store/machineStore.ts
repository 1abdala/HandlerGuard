import { create } from 'zustand'
import type {
  AlarmInfo,
  ComponentId,
  FaultCatalogEntry,
  MachineConfig,
  MachineEvent,
  MachineSnapshot,
  TelemetrySample,
} from '../types/machine'

export const CHART_WINDOW_POINTS = 240
const EVENT_LIMIT = 150
const MIN_CHART_STEP_SEC = 0.45

export type FocusTarget = ComponentId | 'Overview'

interface MachineStore {
  /** Throttled copy of the latest snapshot for DOM panels (the 3D scene reads liveState directly). */
  view: MachineSnapshot | null
  config: MachineConfig | null
  faultCatalog: FaultCatalogEntry[]
  telemetry: TelemetrySample[]
  alarmHistory: AlarmInfo[]
  events: MachineEvent[]
  selected: ComponentId | null
  focus: { target: FocusTarget; token: number }
  commandError: string | null

  setView: (snapshot: MachineSnapshot) => void
  setConfig: (config: MachineConfig) => void
  setFaultCatalog: (catalog: FaultCatalogEntry[]) => void
  setTelemetry: (samples: TelemetrySample[]) => void
  setAlarmHistory: (alarms: AlarmInfo[]) => void
  setEvents: (events: MachineEvent[]) => void
  pushEvent: (event: MachineEvent) => void
  select: (id: ComponentId | null) => void
  focusOn: (target: FocusTarget) => void
  setCommandError: (message: string | null) => void
}

export const useMachineStore = create<MachineStore>((set) => ({
  view: null,
  config: null,
  faultCatalog: [],
  telemetry: [],
  alarmHistory: [],
  events: [],
  selected: null,
  focus: { target: 'Overview', token: 0 },
  commandError: null,

  setView: (snapshot) =>
    set((s) => {
      const sample = snapshot.telemetry
      const last = s.telemetry[s.telemetry.length - 1]
      // A new session restarts simulated time at 0: drop the stale chart history.
      const restarted = last !== undefined && sample.simTime < last.simTime
      let telemetry = restarted ? [] : s.telemetry
      const tail = telemetry[telemetry.length - 1]
      if (
        snapshot.mode === 'Running' &&
        (tail === undefined || sample.simTime - tail.simTime >= MIN_CHART_STEP_SEC)
      ) {
        telemetry = [...telemetry, sample]
        if (telemetry.length > CHART_WINDOW_POINTS)
          telemetry = telemetry.slice(telemetry.length - CHART_WINDOW_POINTS)
      }
      return { view: snapshot, telemetry }
    }),
  setConfig: (config) => set({ config }),
  setFaultCatalog: (faultCatalog) => set({ faultCatalog }),
  setTelemetry: (samples) =>
    set((s) => (s.telemetry.length > 0 ? s : { telemetry: samples.slice(-CHART_WINDOW_POINTS) })),
  setAlarmHistory: (alarmHistory) => set({ alarmHistory }),
  setEvents: (events) => set({ events: events.slice(-EVENT_LIMIT) }),
  pushEvent: (event) =>
    set((s) =>
      s.events.some((e) => e.id === event.id && e.simTime === event.simTime)
        ? s
        : { events: [...s.events, event].slice(-EVENT_LIMIT) },
    ),
  select: (selected) => set({ selected }),
  focusOn: (target) =>
    set((s) => ({
      focus: { target, token: s.focus.token + 1 },
      selected: target === 'Overview' ? null : target,
    })),
  setCommandError: (commandError) => set({ commandError }),
}))
