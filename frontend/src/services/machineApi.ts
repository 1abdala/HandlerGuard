import type {
  AlarmInfo,
  FaultCatalogEntry,
  FaultType,
  MachineConfig,
  MachineEvent,
  MachineSnapshot,
  TelemetrySample,
} from '../types/machine'
import { api } from './api'

export const machineApi = {
  snapshot: () => api.get<MachineSnapshot>('/api/machine/snapshot'),
  config: () => api.get<MachineConfig>('/api/machine/config'),
  faultCatalog: () => api.get<FaultCatalogEntry[]>('/api/faults/catalog'),
  telemetry: (seconds = 120, stride = 5) =>
    api.get<TelemetrySample[]>(`/api/telemetry/recent?seconds=${seconds}&stride=${stride}`),
  alarms: (active = false) => api.get<AlarmInfo[]>(`/api/alarms?active=${active}`),
  events: (limit = 100) => api.get<MachineEvent[]>(`/api/events?limit=${limit}`),
  start: () => api.post<MachineSnapshot>('/api/simulation/start'),
  pause: () => api.post<MachineSnapshot>('/api/simulation/pause'),
  resume: () => api.post<MachineSnapshot>('/api/simulation/resume'),
  reset: () => api.post<MachineSnapshot>('/api/simulation/reset'),
  idle: () => api.post<MachineSnapshot>('/api/simulation/idle'),
  speed: (multiplier: number) => api.post<MachineSnapshot>('/api/simulation/speed', { multiplier }),
  inject: (type: FaultType, recoveryFailsOnce = false) =>
    api.post<MachineSnapshot>('/api/faults/inject', { type, recoveryFailsOnce }),
  clearFault: () => api.post<MachineSnapshot>('/api/faults/clear'),
}
