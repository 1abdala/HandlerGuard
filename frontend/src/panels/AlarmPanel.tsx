import { useMemo } from 'react'
import { COMPONENT_LABEL } from '../scenes/layout'
import { useMachineStore } from '../store/machineStore'
import type { AlarmInfo } from '../types/machine'

export const formatTime = (iso: string): string => {
  const d = new Date(iso)
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleTimeString([], { hour12: false })
}

function AlarmRow({ alarm }: { alarm: AlarmInfo }) {
  return (
    <li
      className={`alarm alarm-${alarm.severity.toLowerCase()} ${alarm.active ? 'alarm-active' : ''}`}
      data-testid="alarm-row"
      data-code={alarm.code}
      data-active={alarm.active}
    >
      <span className="alarm-sev">{alarm.severity}</span>
      <span className="alarm-code">{alarm.code}</span>
      <span className="alarm-time">{formatTime(alarm.raisedAt)}</span>
      <span className="alarm-comp">{COMPONENT_LABEL[alarm.component]}</span>
      <span className="alarm-msg">{alarm.message}</span>
      {!alarm.active && (
        <span className="alarm-cleared">
          cleared {alarm.clearedAt ? formatTime(alarm.clearedAt) : ''} · {alarm.clearReason}
        </span>
      )}
    </li>
  )
}

export function AlarmPanel() {
  const view = useMachineStore((s) => s.view)
  const history = useMachineStore((s) => s.alarmHistory)
  const active = view?.activeAlarms ?? []
  const past = useMemo(
    () =>
      history
        .filter((a) => !a.active)
        .slice()
        .reverse(),
    [history],
  )

  return (
    <div className="alarm-panel" data-testid="alarm-panel">
      <h3>
        Active alarms{' '}
        <span className="count" data-testid="active-alarm-count">
          {active.length}
        </span>
      </h3>
      {active.length === 0 ? (
        <p className="empty" data-testid="no-active-alarms">
          No active alarms. All monitored values are within limits.
        </p>
      ) : (
        <ul className="alarm-list">
          {active.map((a) => (
            <AlarmRow key={a.id} alarm={a} />
          ))}
        </ul>
      )}
      <h3>
        Alarm history <span className="count">{past.length}</span>
      </h3>
      {past.length === 0 ? (
        <p className="empty">No cleared alarms in this session.</p>
      ) : (
        <ul className="alarm-list">
          {past.map((a) => (
            <AlarmRow key={a.id} alarm={a} />
          ))}
        </ul>
      )}
    </div>
  )
}
