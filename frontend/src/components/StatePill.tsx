import type { MachineState, SimulationMode } from '../types/machine'

const TONE: Record<MachineState, string> = {
  Idle: 'idle',
  Loading: 'run',
  Picking: 'run',
  Moving: 'run',
  Testing: 'run',
  Sorting: 'run',
  Faulted: 'fault',
  Recovering: 'warn',
}

export function StatePill({ state, mode }: { state: MachineState; mode: SimulationMode }) {
  const label = mode === 'Stopped' ? 'Stopped' : mode === 'Paused' ? `${state} · Paused` : state
  const tone = mode === 'Stopped' ? 'idle' : TONE[state]
  return (
    <span
      className={`state-pill state-${tone}`}
      data-testid="machine-state"
      data-state={state}
      data-mode={mode}
    >
      {label}
    </span>
  )
}
