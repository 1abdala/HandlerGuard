import type { AlarmView } from '../types/diagnostics'

export interface AlarmGroup {
  key: string
  code: string
  severity: AlarmView['severity']
  component: AlarmView['component']
  /** Every occurrence, in report order. */
  occurrences: AlarmView[]
  /** The same code was also raised by another component, so the code alone would be ambiguous. */
  ambiguous: boolean
}

/**
 * Display-only grouping of the alarms in a report. Only repeats of the same code, component and severity are
 * merged; the report itself is left untouched. Groups keep the order in which they first appear.
 */
export function groupAlarms(alarms: readonly AlarmView[]): AlarmGroup[] {
  const groups = new Map<string, AlarmGroup>()
  for (const a of alarms) {
    const key = `${a.code}|${a.component}|${a.severity}`
    const group = groups.get(key)
    if (group) group.occurrences.push(a)
    else
      groups.set(key, {
        key,
        code: a.code,
        severity: a.severity,
        component: a.component,
        occurrences: [a],
        ambiguous: alarms.some((o) => o.code === a.code && o.component !== a.component),
      })
  }
  return [...groups.values()]
}
