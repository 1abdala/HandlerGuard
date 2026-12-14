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
      <span className={`alarm-state ${alarm.active ? 'alarm-state-active' : ''}`} data-testid="alarm-state">
        {alarm.active ? 'Active' : 'Cleared'}
      </span>
      <span className="alarm-comp">{COMPONENT_LABEL[alarm.component]}</span>
      <span className="alarm-time">
        raised <time dateTime={alarm.raisedAt}>{formatTime(alarm.raisedAt)}</time>
        <span
          className="alarm-sim"
          data-testid="alarm-sim"
          title="Simulated machine time since the run started. It is not a clock time: above 1× speed it runs ahead of the wall clock."
        >
          {' '}
          · sim {alarm.raisedAtSimTime.toFixed(0)} s
        </span>
      </span>
      <span className="alarm-msg">{alarm.message}</span>
      {!alarm.active && (
        <span className="alarm-cleared">
          cleared {alarm.clearedAt ? formatTime(alarm.clearedAt) : ''} · {alarm.clearReason}
        </span>
      )}
    </li>
  )
}

/** Faults before warnings, newest first within a severity. */
export function prioritise(alarms: AlarmInfo[]): AlarmInfo[] {
  const rank = (a: AlarmInfo) => (a.severity === 'Fault' ? 0 : 1)
  return alarms
    .slice()
    .sort((a, b) => rank(a) - rank(b) || new Date(b.raisedAt).getTime() - new Date(a.raisedAt).getTime())
}

export function AlarmPanel() {
  const view = useMachineStore((s) => s.view)
  const history = useMachineStore((s) => s.alarmHistory)
  const active = useMemo(() => prioritise(view?.activeAlarms ?? []), [view?.activeAlarms])
  const faults = active.filter((a) => a.severity === 'Fault').length
  const warnings = active.length - faults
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
      {active.length > 0 && (
        <p className="alarm-summary" data-testid="alarm-summary">
          {faults > 0 && (
            <b className="alarm-summary-fault">{faults === 1 ? '1 fault' : `${faults} faults`}</b>
          )}
          {faults > 0 && warnings > 0 && ' · '}
          {warnings > 0 && (
            <b className="alarm-summary-warn">{warnings === 1 ? '1 warning' : `${warnings} warnings`}</b>
          )}
          <span className="muted"> · faults first</span>
        </p>
      )}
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
