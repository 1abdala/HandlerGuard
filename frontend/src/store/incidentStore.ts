import { create } from 'zustand'
import type { Incident, MonitorStatus } from '../types/diagnostics'

const MAX = 50

interface IncidentStore {
  /** Newest first. */
  incidents: Incident[]
  loaded: boolean
  monitor: MonitorStatus | null
  setIncidents: (i: Incident[]) => void
  setMonitor: (m: MonitorStatus) => void
  upsert: (i: Incident) => void
}

export const useIncidentStore = create<IncidentStore>((set) => ({
  incidents: [],
  loaded: false,
  monitor: null,
  setIncidents: (incidents) => set({ incidents, loaded: true }),
  setMonitor: (monitor) => set({ monitor }),
  upsert: (i) =>
    set((s) => ({
      incidents: [i, ...s.incidents.filter((x) => x.id !== i.id)].sort((a, b) => b.id - a.id).slice(0, MAX),
    })),
}))
