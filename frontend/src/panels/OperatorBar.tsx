import { useState } from 'react'
import { useAppStore } from '../store/appStore'
import { runCommand } from '../services/commands'
import { machineApi } from '../services/machineApi'
import { useMachineStore } from '../store/machineStore'
import type { FaultType } from '../types/machine'

const SPEEDS = [1, 2, 4, 8]

/** Start/pause/reset, speed, and the fault-injection bench controls. */
export function OperatorBar() {
  const view = useMachineStore((s) => s.view)
  const catalog = useMachineStore((s) => s.faultCatalog)
  const error = useMachineStore((s) => s.commandError)
  const setError = useMachineStore((s) => s.setCommandError)
  const [faultType, setFaultType] = useState<FaultType>('VacuumLeak')
  const [failsOnce, setFailsOnce] = useState(false)
  const [busy0, setBusy] = useState(false)
  const live = useAppStore((s) => s.connection === 'connected')
  // While the link is down every command would fail or act on stale information, so none is offered.
  const busy = busy0 || !live

  const act = async (fn: () => Promise<unknown>) => {
    setBusy(true)
    await runCommand(fn as () => Promise<never>)
    setBusy(false)
  }

  if (!view)
    return (
      <div className="operator-bar" data-testid="operator-bar">
        <span className="muted">Connecting to the machine…</span>
      </div>
    )

  const mode = view.mode
  const machineFaulted = view.state === 'Faulted' || view.state === 'Recovering'
  const injected = view.injectedFault
  const canInject = mode !== 'Stopped' && !injected && !machineFaulted
  const canWithdraw = injected !== null && !machineFaulted

  return (
    <div className="operator-bar" data-testid="operator-bar" aria-label="Operator controls">
      <div className="op-group" role="group" aria-label="Simulation">
        {mode === 'Stopped' && (
          <button className="btn btn-primary" disabled={busy} onClick={() => void act(machineApi.start)}>
            ▶ Start simulation
          </button>
        )}
        {mode === 'Running' && (
          <button className="btn" disabled={busy} onClick={() => void act(machineApi.pause)}>
            Pause
          </button>
        )}
        {mode === 'Paused' && (
          <button className="btn btn-primary" disabled={busy} onClick={() => void act(machineApi.resume)}>
            ▶ Resume
          </button>
        )}
        <button
          className="btn"
          disabled={busy || mode !== 'Running' || view.state === 'Idle' || machineFaulted}
          onClick={() => void act(machineApi.idle)}
          title="Finish the device in flight, then go Idle"
        >
          Finish &amp; idle
        </button>
        <button
          className="btn btn-danger"
          disabled={busy}
          onClick={() => void act(machineApi.reset)}
          title="Discard this session and start fresh"
        >
          ↺ Reset
        </button>
      </div>

      <div className="op-group" role="group" aria-label="Speed">
        <span className="op-label">Speed</span>
        {SPEEDS.map((s) => (
          <button
            key={s}
            className={`btn btn-seg ${view.speedMultiplier === s ? 'btn-on' : ''}`}
            aria-pressed={view.speedMultiplier === s}
            disabled={busy}
            onClick={() => void act(() => machineApi.speed(s))}
          >
            {s}×
          </button>
        ))}
      </div>

      <div className="op-group op-fault" role="group" aria-label="Fault injection">
        <span className="op-label">Fault bench</span>
        <select
          value={faultType}
          onChange={(e) => setFaultType(e.target.value as FaultType)}
          aria-label="Fault scenario"
          disabled={!canInject}
        >
          {catalog.map((f) => (
            <option key={f.type} value={f.type}>
              {f.name}
            </option>
          ))}
        </select>
        <label className="chk" title="Simulates a first recovery attempt that does not clear the fault">
          <input
            type="checkbox"
            checked={failsOnce}
            onChange={(e) => setFailsOnce(e.target.checked)}
            disabled={!canInject}
          />{' '}
          first recovery fails
        </label>
        <button
          className="btn btn-warn"
          disabled={busy || !canInject}
          onClick={() => void act(() => machineApi.inject(faultType, failsOnce))}
          title={
            mode === 'Stopped'
              ? 'Start the simulation first'
              : injected
                ? 'A fault is already injected'
                : undefined
          }
        >
          ⚡ Inject fault
        </button>
        <button
          className="btn"
          disabled={busy || !canWithdraw}
          onClick={() => void act(machineApi.clearFault)}
          title={
            machineFaulted
              ? 'A faulted machine can only be cleared by an approved recovery'
              : 'Withdraw the injected scenario'
          }
        >
          Withdraw fault
        </button>
        {injected && (
          <span className="chip chip-warn" data-testid="injected-chip">
            Injected: {injected.type}
          </span>
        )}
      </div>

      {error && (
        <div className="banner banner-error op-error" role="alert" data-testid="command-error">
          {error}
          <button className="link" onClick={() => setError(null)} aria-label="Dismiss error">
            ✕
          </button>
        </div>
      )}
    </div>
  )
}
