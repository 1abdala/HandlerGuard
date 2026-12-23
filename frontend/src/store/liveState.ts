import type { MachineSnapshot } from '../types/machine'
import { motion } from './motion'

/**
 * Latest authoritative snapshot, updated on every SignalR message (~10 Hz). Kept outside React/zustand so the
 * 3D scene can read it every frame without re-rendering DOM panels.
 */
let latest: MachineSnapshot | null = null
const listeners = new Set<(s: MachineSnapshot) => void>()

export function getLatestSnapshot(): MachineSnapshot | null {
  return latest
}

export function setLatestSnapshot(snapshot: MachineSnapshot): void {
  latest = snapshot
  motion.push(snapshot)
  listeners.forEach((l) => l(snapshot))
}

export function subscribeLatest(listener: (s: MachineSnapshot) => void): () => void {
  listeners.add(listener)
  return () => listeners.delete(listener)
}

export function resetLiveState(): void {
  latest = null
  motion.reset()
}
