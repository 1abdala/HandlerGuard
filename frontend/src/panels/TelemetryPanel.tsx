import { useMemo } from 'react'
import { TelemetryChart } from '../components/TelemetryChart'
import { METRICS, formatValue } from '../components/metrics'
import { STATUS_COLOR } from '../scenes/layout'
import { useMachineStore } from '../store/machineStore'
import { StationHealth } from './StationHealth'
import type { TelemetrySample } from '../types/machine'

function latestWhere(
  samples: TelemetrySample[],
  pred: (s: TelemetrySample) => boolean,
): TelemetrySample | undefined {
  for (let i = samples.length - 1; i >= 0; i--) if (pred(samples[i])) return samples[i]
  return undefined
}

/** Live telemetry tiles and trend charts. Every value comes from backend telemetry samples. */
export function TelemetryPanel() {
  const view = useMachineStore((s) => s.view)
  const samples = useMachineStore((s) => s.telemetry)
  const config = useMachineStore((s) => s.config)

  const tiles = useMemo(() => {
    if (!view) return []
    return METRICS.map((m) => {
      // Vacuum is only meaningful while holding; show the most recent stable hold reading.
      const sample =
        m.key === 'vacuum' ? (latestWhere(samples, (s) => s.vacuumStable) ?? undefined) : view.telemetry
      const value = sample ? m.value(sample) : null
      const status = value !== null && config ? m.status(value, config) : 'Normal'
      return { m, value, status }
    })
  }, [view, samples, config])

  if (!view) {
    return (
      <div className="empty" data-testid="telemetry-loading">
        Waiting for machine telemetry…
      </div>
    )
  }

  const t = view.telemetry
  const stopped = view.mode === 'Stopped'
  const emptyMessage = (key: string): string =>
    stopped && samples.length === 0
      ? 'Start the simulation to collect telemetry.'
      : key === 'vacuum'
        ? 'No stable hold reading yet. Vacuum is only measured while the nozzle holds a device.'
        : key === 'cycle'
          ? 'Waiting for the first completed cycle.'
          : 'No samples yet.'
  return (
    <div className="telemetry-panel" data-testid="telemetry-panel">
      <StationHealth />
      <div className="kpi-grid">
        {tiles.map(({ m, value, status }) => (
          <div
            key={m.key}
            className={`kpi kpi-${status.toLowerCase()}`}
            data-testid={`kpi-${m.key}`}
            data-status={status}
          >
            <span className="kpi-label">{m.label}</span>
            <span className="kpi-value">
              {formatValue(value, m.digits)}
              <small>{m.unit}</small>
            </span>
            <i className="kpi-bar" style={{ background: STATUS_COLOR[status] }} />
          </div>
        ))}
        <div className="kpi" data-testid="kpi-pick">
          <span className="kpi-label">Pick success</span>
          <span className="kpi-value">
            {formatValue(t.pickSuccessRatePct, 0)}
            <small>%</small>
          </span>
        </div>
        <div className="kpi" data-testid="kpi-availability">
          <span className="kpi-label">Availability</span>
          <span className="kpi-value">
            {formatValue(t.availabilityPct, 1)}
            <small>%</small>
          </span>
        </div>
        <div className="kpi" data-testid="kpi-test">
          <span className="kpi-label">Test status</span>
          <span className={`kpi-value kpi-test-${t.testStatus.toLowerCase()}`}>
            {t.testStatus === 'None' ? '—' : t.testStatus === 'InProgress' ? 'Testing' : t.testStatus}
          </span>
        </div>
        <div className="kpi" data-testid="kpi-axis">
          <span className="kpi-label">Axis X / Z</span>
          <span className="kpi-value kpi-axis">
            {formatValue(t.axisX, 0)} / {formatValue(t.axisZ, 0)}
            <small>mm</small>
          </span>
        </div>
      </div>
      <div className="charts">
        {METRICS.map((m) => (
          <section key={m.key} className="chart-card">
            <header>
              <span>{m.label}</span>
              <small>{m.unit}</small>
            </header>
            <TelemetryChart metric={m} samples={samples} config={config} emptyMessage={emptyMessage(m.key)} />
          </section>
        ))}
      </div>
    </div>
  )
}
