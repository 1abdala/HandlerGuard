import type { ComponentStatus, MachineConfig, TelemetrySample } from '../types/machine'

export interface MetricDef {
  key: string
  label: string
  unit: string
  digits: number
  value: (t: TelemetrySample) => number | null
  status: (v: number, c: MachineConfig) => ComponentStatus
  /** Reference lines drawn on the chart. */
  lines?: (c: MachineConfig) => Array<{ y: number; label: string; kind: 'warn' | 'fault' | 'base' }>
}

const high =
  (warn: number, fault?: number) =>
  (v: number): ComponentStatus =>
    fault !== undefined && v > fault ? 'Fault' : v > warn ? 'Warning' : 'Normal'

export const METRICS: MetricDef[] = [
  {
    key: 'vacuum',
    label: 'Hold vacuum',
    unit: 'kPa',
    digits: 1,
    value: (t) => (t.vacuumStable ? t.vacuumKpa : null),
    status: (v, c) =>
      v < c.thresholds.vacuumFaultKpa ? 'Fault' : v < c.thresholds.vacuumWarnKpa ? 'Warning' : 'Normal',
    lines: (c) => [
      { y: c.baselines.vacuumHoldKpa, label: 'baseline', kind: 'base' },
      { y: c.thresholds.vacuumWarnKpa, label: 'warn', kind: 'warn' },
      { y: c.thresholds.vacuumFaultKpa, label: 'fault', kind: 'fault' },
    ],
  },
  {
    key: 'positioning',
    label: 'Positioning error',
    unit: 'µm',
    digits: 1,
    value: (t) => t.positioningErrorUm,
    status: (v, c) => high(c.thresholds.positioningWarnUm, c.thresholds.positioningFaultUm)(v),
    lines: (c) => [
      { y: c.thresholds.positioningWarnUm, label: 'warn', kind: 'warn' },
      { y: c.thresholds.positioningFaultUm, label: 'fault', kind: 'fault' },
    ],
  },
  {
    key: 'current',
    label: 'Motor current',
    unit: 'A',
    digits: 2,
    value: (t) => t.motorCurrentA,
    status: (v, c) => high(c.thresholds.motorWarnA)(v),
    lines: (c) => [{ y: c.thresholds.motorWarnA, label: 'warn', kind: 'warn' }],
  },
  {
    key: 'vision',
    label: 'Vision response',
    unit: 'ms',
    digits: 0,
    value: (t) => t.visionResponseMs,
    status: (v, c) => high(c.thresholds.visionWarnMs, c.thresholds.visionTimeoutMs)(v),
    lines: (c) => [
      { y: c.thresholds.visionWarnMs, label: 'warn', kind: 'warn' },
      { y: c.thresholds.visionTimeoutMs, label: 'timeout', kind: 'fault' },
    ],
  },
  {
    key: 'temperature',
    label: 'Axis temperature',
    unit: '°C',
    digits: 1,
    value: (t) => t.temperatureC,
    status: (v, c) => high(c.thresholds.temperatureWarnC)(v),
    lines: (c) => [{ y: c.thresholds.temperatureWarnC, label: 'warn', kind: 'warn' }],
  },
  {
    key: 'cycle',
    label: 'Cycle time',
    unit: 's',
    digits: 1,
    value: (t) => (t.cycleTimeSec > 0 ? t.cycleTimeSec : null),
    status: (v, c) => high(c.thresholds.cycleTimeWarnSec)(v),
    lines: (c) => [
      { y: c.baselines.cycleTimeSec, label: 'baseline', kind: 'base' },
      { y: c.thresholds.cycleTimeWarnSec, label: 'warn', kind: 'warn' },
    ],
  },
]

export const formatValue = (v: number | null, digits: number): string =>
  v === null || Number.isNaN(v) ? '—' : v.toFixed(digits)
