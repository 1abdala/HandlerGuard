import { create } from 'zustand'
import type { ConnectionState, HealthResponse } from '../types/api'

interface AppState {
  connection: ConnectionState
  health: HealthResponse | null
  healthError: string | null
  setConnection: (state: ConnectionState) => void
  setHealth: (health: HealthResponse) => void
  setHealthError: (message: string) => void
}

export const useAppStore = create<AppState>((set) => ({
  connection: 'connecting',
  health: null,
  healthError: null,
  setConnection: (connection) => set({ connection }),
  setHealth: (health) => set({ health, healthError: null }),
  setHealthError: (healthError) => set({ healthError, health: null }),
}))
