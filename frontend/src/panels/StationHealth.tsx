import { COMPONENT_LABEL, STATUS_COLOR } from '../scenes/layout'
import { useMachineStore } from '../store/machineStore'
import type { ComponentId, ComponentStatus } from '../types/machine'

interface Station {
  key: string
  label: string
  members: ComponentId[]
  /** Camera/inspector target when the station is clicked (the member that is worst, else this one). */
  primary: ComponentId
}

/** Operator-facing stations and the simulator components that make them up. */
export const STATIONS: Station[] = [
  { key: 'tray', label: 'Input tray', members: ['InputTray'], primary: 'InputTray' },
  { key: 'pick', label: 'Pick-and-place', members: ['PickArm', 'GantryAxis'], primary: 'PickArm' },
  {
    key: 'stage',
    label: 'Positioning & vision',
    members: ['PositioningStage', 'VisionCamera'],
    primary: 'PositioningStage',
  },
  { key: 'socket', label: 'Test socket', members: ['TestSocket'], primary: 'TestSocket' },
  { key: 'sort', label: 'Sort & output', members: ['SortGate', 'PassBin', 'FailBin'], primary: 'SortGate' },
]

const RANK: Record<ComponentStatus, number> = { Normal: 0, Warning: 1, Fault: 2 }
const TEXT: Record<ComponentStatus, string> = { Normal: 'Normal', Warning: 'Warning', Fault: 'Fault' }

/** The status of a station is the worst status of its components, taken straight from the simulator snapshot. */
export function stationStatus(
  station: Station,
  components: Array<{ id: ComponentId; status: ComponentStatus; detail: string | null }>,
): { status: ComponentStatus; worst: ComponentId; detail: string | null } {
  let worst = station.primary
  let status: ComponentStatus = 'Normal'
  let detail: string | null = null
  for (const id of station.members) {
    const c = components.find((x) => x.id === id)
    if (c && RANK[c.status] > RANK[status]) {
      status = c.status
      worst = id
      detail = c.detail
    }
  }
  return { status, worst, detail }
}

/** One row of five cards: where in the machine something is wrong. Click a card to fly the camera there. */
export function StationHealth() {
  const components = useMachineStore((s) => s.view?.components)
  const focusOn = useMachineStore((s) => s.focusOn)
  if (!components) return null
  return (
    <section className="stations" aria-label="Station health" data-testid="station-health">
      {STATIONS.map((st) => {
        const { status, worst, detail } = stationStatus(st, components)
        return (
          <button
            key={st.key}
            type="button"
            className={`station station-${status.toLowerCase()}`}
            data-testid={`station-${st.key}`}
            data-status={status}
            onClick={() => focusOn(worst)}
            title={detail ?? `${st.label}: ${TEXT[status]}. Click to focus the 3D view.`}
            aria-label={`${st.label}: ${TEXT[status]}${status !== 'Normal' ? `, ${COMPONENT_LABEL[worst]}` : ''}`}
          >
            <i className="station-dot" style={{ background: STATUS_COLOR[status] }} aria-hidden />
            <span className="station-name">{st.label}</span>
            <span className="station-state">{TEXT[status]}</span>
          </button>
        )
      })}
    </section>
  )
}
