import { StatePill } from '../components/StatePill'
import { useMachineStore, type FocusTarget } from '../store/machineStore'
import { ComponentInspector } from './ComponentInspector'

const PRESETS: Array<{ id: FocusTarget; label: string }> = [
  { id: 'Overview', label: 'Overview' },
  { id: 'InputTray', label: 'Tray' },
  { id: 'PickArm', label: 'Arm' },
  { id: 'PositioningStage', label: 'Stage' },
  { id: 'TestSocket', label: 'Socket' },
  { id: 'SortGate', label: 'Gate & bins' },
]

/** Share of tested devices that passed; '—' until the first device has been sorted. */
export function yieldLabel(passed: number, failed: number): string {
  const tested = passed + failed
  return tested === 0 ? '—' : `${Math.round((passed / tested) * 100)}%`
}

/** HUD drawn on top of the 3D view: state, step, counters, legend, camera presets and the selected component. */
export function ViewportOverlay() {
  const view = useMachineStore((s) => s.view)
  const focusOn = useMachineStore((s) => s.focusOn)
  const selected = useMachineStore((s) => s.selected)

  return (
    <div className="hud" data-testid="hud">
      <div className="hud-tl">
        {view ? (
          <>
            <StatePill state={view.state} mode={view.mode} />
            <span className="hud-step" data-testid="machine-step">
              {view.step}
            </span>
            <span
              className="hud-meta"
              title="In-memory run number of the simulator. The History tab lists stored sessions, which are numbered separately."
            >
              Run {view.sessionNumber} · t {view.simTime.toFixed(1)} s
            </span>
          </>
        ) : (
          <span className="hud-step">Connecting…</span>
        )}
      </div>
      <div className="hud-tr">
        {view && (
          <div className="counters" data-testid="counters">
            <div>
              <b>{view.counters.processed}</b>
              <span>processed</span>
            </div>
            <div>
              <b className="c-ok">{view.counters.passed}</b>
              <span>pass</span>
            </div>
            <div>
              <b className="c-bad">{view.counters.failed}</b>
              <span>fail</span>
            </div>
            <div>
              <b className="c-warn">{view.counters.dropped}</b>
              <span>dropped</span>
            </div>
            <div className="kpi-yield" title="Passed devices as a share of all tested devices">
              <b data-testid="yield">{yieldLabel(view.counters.passed, view.counters.failed)}</b>
              <span>yield</span>
            </div>
          </div>
        )}
        <div className="legend" aria-label="Status legend">
          <span>
            <i className="dot dot-ok" /> Normal
          </span>
          <span>
            <i className="dot dot-warn" /> Warning
          </span>
          <span>
            <i className="dot dot-fault" /> Fault
          </span>
        </div>
      </div>
      <div className="hud-bl" role="group" aria-label="Camera presets">
        {PRESETS.map((p) => (
          <button
            key={p.id}
            className={`btn btn-seg ${selected === p.id ? 'btn-on' : ''}`}
            onClick={() => focusOn(p.id)}
          >
            {p.label}
          </button>
        ))}
      </div>
      <div className="hud-br">
        {selected ? (
          <ComponentInspector />
        ) : (
          <span className="hint">Drag to orbit · scroll to zoom · click a part to focus</span>
        )}
      </div>
    </div>
  )
}
