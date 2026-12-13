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
  binOffsetY: 65,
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

export const ARM_BEAM_Y = 2.1
export const ARM_HOUSING_BOTTOM_Y = 1.35

export interface Bounds {
  center: [number, number, number]
  size: [number, number, number]
}

export function componentBounds(id: ComponentId, l: Layout): Bounds {
  const x = (mm: number) => toSceneX(mm)
  switch (id) {
    case 'InputTray':
      return { center: [x(l.trayX), 0.12, 0], size: [1.7, 0.4, 1.35] }
    case 'GantryAxis':
      return { center: [0, ARM_BEAM_Y, 0], size: [9.0, 0.34, 0.5] }
    case 'PickArm':
      // Positioned relative to the arm carriage by the arm itself.
      return { center: [0, 1.1, 0], size: [0.62, 1.75, 0.62] }
    case 'PositioningStage':
      return { center: [x(l.stageX), 0.12, 0], size: [1.15, 0.32, 1.15] }
    case 'VisionCamera':
      return { center: [x(l.stageX), 1.15, -0.62], size: [0.62, 0.55, 0.62] }
    case 'TestSocket':
      return { center: [x(l.socketX), 0.2, 0], size: [1.2, 0.6, 1.2] }
    case 'SortGate':
      return { center: [x(l.gateX), 0.17, 0], size: [0.85, 0.42, 0.85] }
    case 'PassBin':
      return { center: [x(l.gateX), 0.1, toSceneZ(l.binOffsetY)], size: [0.75, 0.3, 0.75] }
    case 'FailBin':
      return { center: [x(l.gateX), 0.1, -toSceneZ(l.binOffsetY)], size: [0.75, 0.3, 0.75] }
  }
}

export interface CameraPose {
  position: [number, number, number]
  target: [number, number, number]
}

export const OVERVIEW_POSE: CameraPose = { position: [0.3, 4.7, 9.9], target: [0, 0.45, 0] }

export function cameraPoseFor(id: ComponentId | 'Overview', l: Layout, armXmm: number): CameraPose {
  if (id === 'Overview') return OVERVIEW_POSE
  if (id === 'GantryAxis') return { position: [0, 3.2, 5.6], target: [0, 1.6, 0] }
  if (id === 'PickArm') {
    const ax = toSceneX(armXmm)
    return { position: [ax + 1.3, 2.3, 2.6], target: [ax, 0.9, 0] }
  }
  const b = componentBounds(id, l)
  const [cx, cy, cz] = b.center
  return { position: [cx + 1.1, cy + 1.7, cz + 2.9], target: [cx, cy + 0.1, cz] }
}

export const clamp01 = (v: number): number => Math.min(1, Math.max(0, v))
