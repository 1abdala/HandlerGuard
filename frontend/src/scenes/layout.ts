import * as THREE from 'three'
import type { ComponentId, ComponentStatus, DeviceStatus, MachineConfig } from '../types/machine'

/** 1 scene unit = 100 mm. Machine X runs along the rail, machine Y is lateral (scene Z), machine Z is height (scene Y). */
export const MM = 0.01
export const CENTER_X_MM = 340

export type Layout = MachineConfig['layout']

/** Mirrors the backend defaults so the scene renders correctly before /api/machine/config arrives. */
export const DEFAULT_LAYOUT: Layout = {
  trayX: 0,
  stageX: 240,
  socketX: 480,
  gateX: 680,
  binOffsetY: 70,
  pickZ: 78,
  placeZ: 78,
  gripperTopHeight: 90,
  trayCapacity: 12,
}

export const toSceneX = (xMm: number): number => (xMm - CENTER_X_MM) * MM
export const toSceneZ = (yMm: number): number => yMm * MM
export const toSceneY = (zMm: number): number => zMm * MM

export const STATUS_COLOR: Record<ComponentStatus, string> = {
  Normal: '#2fd27a',
  Warning: '#ffb020',
  Fault: '#ff4d4f',
}

export const COMPONENT_LABEL: Record<ComponentId, string> = {
  InputTray: 'Input tray',
  PickArm: 'Pick-and-place arm',
  GantryAxis: 'Gantry axis',
  PositioningStage: 'Positioning stage',
  VisionCamera: 'Vision camera',
  TestSocket: 'Test socket',
  SortGate: 'Sort gate',
  PassBin: 'Pass bin',
  FailBin: 'Fail bin',
}

export const DEVICE_COLOR: Record<DeviceStatus, string> = {
  Queued: '#8fa3bd',
  Picked: '#d5e0ee',
  Inspected: '#a9dcff',
  Testing: '#ffb020',
  Passed: '#2fd27a',
  Failed: '#ff6b6b',
  Held: '#ff9f43',
  Dropped: '#59616d',
  Purged: '#59616d',
}

/** Heights (scene units, 1 = 100 mm). The deck plate is recessed; every station rises from it to a common work surface. */
export const DECK_Y = -0.55
export const FLOOR_Y = -2.22
/** Top of the carriers/sockets/stages: devices (35 mm thick) rest on this plane. */
export const WORK_Y = 0.0825
/** Sort gate and bins, matching HandlerMechanics.cs: pivot axis, flap surface above the pivot, half length of the flap, bin floor. */
export const GATE_PIVOT_Y = 0.164
export const GATE_SURFACE = 0.05
export const GATE_HALF_LENGTH = 0.32
export const BIN_FLOOR_Y = -0.08
/** Contactor: how far behind the socket it parks, how far the plunger travels, and where the pusher ends when pressed. */
export const CONTACTOR_PARK_Z = -0.45
export const PLUNGER_STROKE = 0.23
export const PUSHER_Y = 0.1205
export const TOP_Y = 2.55
export const FRAME_X = 4.6
export const FRAME_Z = 1.8
export const ARM_BEAM_Y = 1.8
export const ARM_HOUSING_BOTTOM_Y = 1.05

/** Everything that belongs to the machine, conveyor stubs and signal tower included (used to check the camera framing). */
export const MACHINE_EXTENT = { min: [-5.5, FLOOR_Y, -2.0], max: [5.5, TOP_Y + 0.85, 2.1] } as const

export interface Bounds {
  center: [number, number, number]
  size: [number, number, number]
}

export function componentBounds(id: ComponentId, l: Layout): Bounds {
  const x = (mm: number) => toSceneX(mm)
  switch (id) {
    case 'InputTray':
      return { center: [x(l.trayX), -0.1, -0.1], size: [2.0, 0.9, 2.1] }
    case 'GantryAxis':
      return { center: [0, ARM_BEAM_Y, 0], size: [9.0, 0.5, 0.7] }
    case 'PickArm':
      // Positioned relative to the arm carriage by the arm itself.
      return { center: [0, 1.1, 0.1], size: [0.7, 2.2, 0.8] }
    case 'PositioningStage':
      return { center: [x(l.stageX), -0.12, 0], size: [1.5, 0.85, 1.5] }
    case 'VisionCamera':
      return { center: [x(l.stageX), 1.2, -0.7], size: [0.62, 0.8, 0.9] }
    case 'TestSocket':
      return { center: [x(l.socketX), 0.12, 0], size: [1.5, 1.34, 1.5] }
    case 'SortGate':
      return { center: [x(l.gateX), -0.1, 0], size: [0.9, 0.9, 0.62] }
    case 'PassBin':
      return { center: [x(l.gateX), -0.2, toSceneZ(l.binOffsetY)], size: [0.8, 0.7, 0.8] }
    case 'FailBin':
      return { center: [x(l.gateX), -0.2, -toSceneZ(l.binOffsetY)], size: [0.8, 0.7, 0.8] }
  }
}

export interface CameraPose {
  position: [number, number, number]
  target: [number, number, number]
}

/** Elevated three-quarter view from the operator side that frames the whole machine, both conveyor stubs included. */
const DEFAULT_OVERVIEW: CameraPose = { position: [5.0, 6.2, 14.8], target: [0, 0.3, 0] }

/** `?cam=px,py,pz,tx,ty,tz` starts the overview from another pose (used to capture reference angles). */
function overviewPose(): CameraPose {
  const raw = typeof location === 'undefined' ? null : new URLSearchParams(location.search).get('cam')
  const v = raw?.split(',').map(Number)
  if (!v || v.length !== 6 || v.some((n) => !Number.isFinite(n))) return DEFAULT_OVERVIEW
  return { position: [v[0], v[1], v[2]], target: [v[3], v[4], v[5]] }
}
export const OVERVIEW_POSE: CameraPose = overviewPose()

export const CAMERA_FOV = 30

/**
 * The overview pose pulled back (along its own viewing direction) just far enough that the whole machine, conveyors
 * included, fits the viewport at the given aspect ratio, with a small margin.
 */
export function fitOverview(aspect: number, margin = 0.95): CameraPose {
  const target = new THREE.Vector3(...OVERVIEW_POSE.target)
  const dir = new THREE.Vector3(...OVERVIEW_POSE.position).sub(target).normalize()
  const { min, max } = MACHINE_EXTENT
  const corners: THREE.Vector3[] = []
  for (const x of [min[0], max[0]])
    for (const y of [min[1], max[1]])
      for (const z of [min[2], max[2]]) corners.push(new THREE.Vector3(x, y, z))
  const cam = new THREE.PerspectiveCamera(CAMERA_FOV, Math.max(0.5, aspect), 0.1, 120)
  const fits = (d: number): boolean => {
    cam.position.copy(target).addScaledVector(dir, d)
    cam.lookAt(target)
    cam.updateMatrixWorld()
    cam.updateProjectionMatrix()
    return corners.every((c) => {
      const p = c.clone().project(cam)
      return Math.abs(p.x) <= margin && Math.abs(p.y) <= margin
    })
  }
  let lo = 4
  let hi = 70
  for (let i = 0; i < 24; i++) {
    const mid = (lo + hi) / 2
    if (fits(mid)) hi = mid
    else lo = mid
  }
  const p = target.clone().addScaledVector(dir, hi)
  return { position: [p.x, p.y, p.z], target: OVERVIEW_POSE.target }
}

export function cameraPoseFor(
  id: ComponentId | 'Overview',
  l: Layout,
  armXmm: number,
  aspect = 1.5,
): CameraPose {
  if (id === 'Overview') return fitOverview(aspect)
  if (id === 'GantryAxis') return { position: [0, 3.0, 6.5], target: [0, 1.5, 0] }
  if (id === 'PickArm') {
    const ax = toSceneX(armXmm)
    return { position: [ax + 2.1, 2.0, 4.8], target: [ax, 0.75, 0] }
  }
  const b = componentBounds(id, l)
  const [cx, cy, cz] = b.center
  // The sorting assemblies are small and sit at the right-hand end, so they get a slightly wider view.
  const wide = id === 'SortGate' || id === 'PassBin' || id === 'FailBin'
  const [ox, oy, oz] = wide ? [-2.4, 3.0, 5.6] : [1.1, 1.7, 2.9]
  return { position: [cx + ox, cy + oy, cz + oz], target: [cx, cy + 0.15, wide ? 0.1 : cz] }
}

export const clamp01 = (v: number): number => Math.min(1, Math.max(0, v))
