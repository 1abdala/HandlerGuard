import { useEffect, useRef, useState } from 'react'
import { CartesianGrid, Line, LineChart, ReferenceLine, XAxis, YAxis } from 'recharts'
import { type MetricDef } from './metrics'
import type { MachineConfig, TelemetrySample } from '../types/machine'
import { STATUS_COLOR } from '../scenes/layout'

const LINE_COLOR = { warn: STATUS_COLOR.Warning, fault: STATUS_COLOR.Fault, base: '#4a6a8a' }

interface Props {
  metric: MetricDef
  samples: TelemetrySample[]
  config: MachineConfig | null
  width?: number
  height?: number
  /** Shown over the chart while there is nothing to plot, so an empty chart is never unexplained. */
  emptyMessage?: string
}

/** Width of an element, tracked with a ResizeObserver; `fallback` where one is unavailable (tests, old browsers). */
function useWidth(fallback: number) {
  const ref = useRef<HTMLDivElement>(null)
  const [w, setW] = useState(fallback)
  useEffect(() => {
    const el = ref.current
    if (!el || typeof ResizeObserver === 'undefined') return
    const ro = new ResizeObserver(([entry]) => {
      const next = Math.floor(entry.contentRect.width)
      if (next > 80) setW(next)
    })
    ro.observe(el)
    return () => ro.disconnect()
  }, [])
  return [ref, w] as const
}

/** Rolling line chart of one metric, fed from real backend telemetry samples. */
export function TelemetryChart({ metric, samples, config, width = 390, height = 92, emptyMessage }: Props) {
  const [ref, measured] = useWidth(width)
  const data = samples.map((s) => ({ t: s.simTime, v: metric.value(s) }))
  const lines = config && metric.lines ? metric.lines(config) : []
  const values = data.map((d) => d.v).filter((v): v is number => v !== null)
  const lo = Math.min(...values, ...lines.map((l) => l.y))
  const hi = Math.max(...values, ...lines.map((l) => l.y))
  const pad = Math.max((hi - lo) * 0.12, 0.5)
  const domain: [number, number] =
    values.length === 0 && lines.length === 0
      ? [0, 1]
      : [Math.floor((lo - pad) * 10) / 10, Math.ceil((hi + pad) * 10) / 10]

  return (
    <div
      ref={ref}
      className="chart"
      data-testid={`chart-${metric.key}`}
      role="img"
      aria-label={`${metric.label} trend`}
      data-empty={values.length === 0}
    >
      {values.length === 0 && emptyMessage && (
        <p className="chart-empty" data-testid={`chart-empty-${metric.key}`}>
          {emptyMessage}
        </p>
      )}
      <LineChart
        width={measured}
        height={height}
        data={data}
        margin={{ top: 4, right: 8, bottom: 0, left: 0 }}
      >
        <CartesianGrid stroke="#1d2a3b" strokeDasharray="3 4" />
        <XAxis dataKey="t" type="number" domain={['dataMin', 'dataMax']} hide />
        <YAxis
          domain={domain}
          width={38}
          tick={{ fill: '#7d8da1', fontSize: 10 }}
          tickCount={4}
          allowDataOverflow
        />
        {lines.map((l) => (
          <ReferenceLine
            key={l.label}
            y={l.y}
            stroke={LINE_COLOR[l.kind]}
            strokeDasharray={l.kind === 'base' ? '2 4' : '5 3'}
            strokeOpacity={0.75}
          />
        ))}
        <Line
          type="monotone"
          dataKey="v"
          stroke="#3aa3ff"
          strokeWidth={1.6}
          dot={false}
          isAnimationActive={false}
          connectNulls
        />
      </LineChart>
    </div>
  )
}
