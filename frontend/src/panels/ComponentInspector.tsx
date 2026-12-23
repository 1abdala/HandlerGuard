import { formatValue } from '../components/metrics'
import { COMPONENT_LABEL, STATUS_COLOR } from '../scenes/layout'
import { useMachineStore } from '../store/machineStore'
import type { ComponentId, MachineSnapshot, TelemetrySample } from '../types/machine'

function readings(
  id: ComponentId,
  v: MachineSnapshot,
  lastHold: TelemetrySample | undefined,
): Array<[string, string]> {
  const t = v.telemetry
  switch (id) {
    case 'InputTray':
      return [
        ['Tray', `#${v.tray.trayNumber}`],
        ['Devices left', `${v.tray.remaining} / ${v.tray.capacity}`],
      ]
    case 'PickArm':
      return [
        ['Hold vacuum', `${formatValue(lastHold?.vacuumKpa ?? null, 1)} kPa`],
        ['Pick success', `${formatValue(t.pickSuccessRatePct, 0)} %`],
        ['Pick failures', String(v.counters.pickFailures)],
        ['Dropped', String(v.counters.dropped)],
      ]
    case 'GantryAxis':
      return [
        ['Motor current', `${formatValue(t.motorCurrentA, 2)} A`],
        ['Temperature', `${formatValue(t.temperatureC, 1)} °C`],
        ['Axis X / Z', `${formatValue(t.axisX, 0)} / ${formatValue(t.axisZ, 0)} mm`],
        ['Cycle time', t.cycleTimeSec > 0 ? `${formatValue(t.cycleTimeSec, 1)} s` : '—'],
      ]
    case 'PositioningStage':
      return [['Positioning error', `${formatValue(t.positioningErrorUm, 1)} µm`]]
    case 'VisionCamera':
      return [['Response time', `${formatValue(t.visionResponseMs, 0)} ms`]]
    case 'TestSocket':
      return [
        ['Test status', t.testStatus],
        ['Contactor', v.contactorEngaged ? 'pressed' : 'raised'],
      ]
    case 'SortGate':
      return [['Gate', v.sortGate]]
    case 'PassBin':
      return [['Devices', String(v.counters.passed)]]
    case 'FailBin':
      return [['Devices', String(v.counters.failed)]]
  }
}

export function ComponentInspector() {
  const view = useMachineStore((s) => s.view)
  const selected = useMachineStore((s) => s.selected)
  const samples = useMachineStore((s) => s.telemetry)
  const focusOn = useMachineStore((s) => s.focusOn)
  if (!view || !selected) return null

  const comp = view.components.find((c) => c.id === selected)
  const alarms = view.activeAlarms.filter((a) => a.component === selected)
  const lastHold = [...samples].reverse().find((s) => s.vacuumStable)
  const status = comp?.status ?? 'Normal'

  return (
    <aside
      className="inspector"
      data-testid="component-inspector"
      data-component={selected}
      data-status={status}
    >
      <header>
        <b>{COMPONENT_LABEL[selected]}</b>
        <span className="chip" style={{ borderColor: STATUS_COLOR[status], color: STATUS_COLOR[status] }}>
          {status}
        </span>
        <button className="link" onClick={() => focusOn('Overview')} aria-label="Close inspector">
          ✕
        </button>
      </header>
      <dl>
        {readings(selected, view, lastHold).map(([k, val]) => (
          <div key={k}>
            <dt>{k}</dt>
            <dd>{val}</dd>
          </div>
        ))}
      </dl>
      {alarms.length > 0 && (
        <ul className="inspector-alarms">
          {alarms.map((a) => (
            <li key={a.id} className={`alarm-${a.severity.toLowerCase()}`}>
              <b>{a.code}</b> {a.message}
            </li>
          ))}
        </ul>
      )}
    </aside>
  )
}
