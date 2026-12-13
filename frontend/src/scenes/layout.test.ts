import * as THREE from 'three'
import { describe, expect, it } from 'vitest'
import {
  DECK_Y,
  DEFAULT_LAYOUT,
  FRAME_X,
  FRAME_Z,
  MACHINE_EXTENT,
  MM,
  OVERVIEW_POSE,
  WORK_Y,
  ARM_BEAM_Y,
  CAMERA_FOV,
  fitOverview,
  ARM_HOUSING_BOTTOM_Y,
  TOP_Y,
  STATUS_COLOR,
  cameraPoseFor,
  componentBounds,
  toSceneX,
  toSceneY,
  toSceneZ,
} from './layout'
import type { ComponentId } from '../types/machine'

const IDS: ComponentId[] = [
  'InputTray',
  'PickArm',
  'GantryAxis',
  'PositioningStage',
  'VisionCamera',
  'TestSocket',
  'SortGate',
  'PassBin',
  'FailBin',
]

describe('scene coordinates', () => {
  it('maps machine millimetres to centred scene units', () => {
    expect(toSceneX(340)).toBe(0)
    expect(toSceneX(0)).toBeCloseTo(-3.4)
    expect(toSceneX(680)).toBeCloseTo(3.4)
    expect(toSceneY(90)).toBeCloseTo(90 * MM)
    expect(toSceneZ(65)).toBeCloseTo(0.65)
  })

  it('places stations left-to-right in process order', () => {
    const xs = [
      DEFAULT_LAYOUT.trayX,
      DEFAULT_LAYOUT.stageX,
      DEFAULT_LAYOUT.socketX,
      DEFAULT_LAYOUT.gateX,
    ].map(toSceneX)
    expect(xs).toEqual([...xs].sort((a, b) => a - b))
  })

  it('puts the pass bin and fail bin on opposite sides of the gate', () => {
    const pass = componentBounds('PassBin', DEFAULT_LAYOUT).center
    const fail = componentBounds('FailBin', DEFAULT_LAYOUT).center
    expect(pass[2]).toBeGreaterThan(0)
    expect(fail[2]).toBeLessThan(0)
    expect(pass[0]).toBe(fail[0])
  })

  it('defines bounds with positive size for every component', () => {
    for (const id of IDS) {
      const b = componentBounds(id, DEFAULT_LAYOUT)
      expect(b.size.every((v) => v > 0)).toBe(true)
    }
  })

  it('follows the arm for the PickArm camera focus and centres on other components', () => {
    const at0 = cameraPoseFor('PickArm', DEFAULT_LAYOUT, 0)
    const at600 = cameraPoseFor('PickArm', DEFAULT_LAYOUT, 600)
    expect(at600.target[0]).toBeGreaterThan(at0.target[0])
    const socket = cameraPoseFor('TestSocket', DEFAULT_LAYOUT, 0)
    expect(socket.target[0]).toBeCloseTo(toSceneX(DEFAULT_LAYOUT.socketX))
    expect(cameraPoseFor('Overview', DEFAULT_LAYOUT, 0).position[2]).toBeGreaterThan(5)
  })

  it('uses green, amber and red for normal, warning and fault', () => {
    expect(STATUS_COLOR.Normal).toBe('#2fd27a')
    expect(STATUS_COLOR.Warning).toBe('#ffb020')
    expect(STATUS_COLOR.Fault).toBe('#ff4d4f')
  })

  it('keeps every station inside the enclosure and above the deck plate', () => {
    for (const id of IDS.filter((i) => i !== 'GantryAxis' && i !== 'PickArm')) {
      const { center, size } = componentBounds(id, DEFAULT_LAYOUT)
      expect(center[0] - size[0] / 2, id).toBeGreaterThan(-FRAME_X)
      expect(center[0] + size[0] / 2, id).toBeLessThan(FRAME_X)
      expect(center[2] - size[2] / 2, id).toBeGreaterThan(-FRAME_Z - 0.1)
      expect(center[2] + size[2] / 2, id).toBeLessThan(FRAME_Z)
      expect(center[1] - size[1] / 2, id).toBeGreaterThanOrEqual(DECK_Y - 0.01)
    }
  })

  it('lets the Z axis reach the pick height under the gantry without the housing hitting the work surface', () => {
    const lowestTip = (DEFAULT_LAYOUT.gripperTopHeight - DEFAULT_LAYOUT.pickZ) * MM
    expect(lowestTip).toBeGreaterThan(WORK_Y)
    expect(ARM_HOUSING_BOTTOM_Y).toBeLessThan(ARM_BEAM_Y)
    expect(ARM_BEAM_Y).toBeLessThan(TOP_Y)
    // the nozzle at full retraction still hangs below the housing
    expect((DEFAULT_LAYOUT.gripperTopHeight - 0) * MM).toBeLessThanOrEqual(ARM_HOUSING_BOTTOM_Y)
  })
})

describe('camera presets', () => {
  const presets: Array<ComponentId | 'Overview'> = [
    'InputTray',
    'PickArm',
    'PositioningStage',
    'TestSocket',
    'SortGate',
    'PassBin',
    'FailBin',
  ]

  it.each(presets)(
    'the %s preset looks in from the open operator side, not through a post or an end guard',
    (id) => {
      const pose = cameraPoseFor(id, DEFAULT_LAYOUT, 480)
      // in front of the light curtain, and between the corner posts so no frame post stands between camera and target
      expect(pose.position[2]).toBeGreaterThan(FRAME_Z + 0.9)
      expect(Math.abs(pose.position[0])).toBeLessThan(FRAME_X - 0.3)
      // and looking down at the assembly rather than along the deck
      expect(pose.position[1]).toBeGreaterThan(pose.target[1] + 1.0)
    },
  )

  it('the gate preset frames the gate and both bins (target on the gate, wide enough to see both drawers)', () => {
    const pose = cameraPoseFor('SortGate', DEFAULT_LAYOUT, 0)
    expect(pose.target[0]).toBeCloseTo(toSceneX(DEFAULT_LAYOUT.gateX))
    const dist = new THREE.Vector3(...pose.position).distanceTo(new THREE.Vector3(...pose.target))
    expect(dist).toBeGreaterThan(4)
  })
})

describe('default overview camera', () => {
  const frame = (pose: { position: number[]; target: number[] }, aspect: number) => {
    const cam = new THREE.PerspectiveCamera(CAMERA_FOV, aspect, 0.1, 120)
    cam.position.set(pose.position[0], pose.position[1], pose.position[2])
    cam.lookAt(new THREE.Vector3(pose.target[0], pose.target[1], pose.target[2]))
    cam.updateMatrixWorld()
    cam.updateProjectionMatrix()
    const { min, max } = MACHINE_EXTENT
    const xs: number[] = []
    const ys: number[] = []
    for (const x of [min[0], max[0]])
      for (const y of [min[1], max[1]])
        for (const z of [min[2], max[2]]) {
          const p = new THREE.Vector3(x, y, z).project(cam)
          xs.push(p.x)
          ys.push(p.y)
        }
    return { width: Math.max(...xs) - Math.min(...xs), height: Math.max(...ys) - Math.min(...ys), xs, ys }
  }

  it('the static starting pose already shows the whole machine in a typical 3:2 viewport', () => {
    const f = frame(OVERVIEW_POSE, 1.5)
    expect(Math.max(...f.xs.map(Math.abs))).toBeLessThanOrEqual(1)
    expect(Math.max(...f.ys.map(Math.abs))).toBeLessThanOrEqual(1)
  })

  it.each([1.0, 1.3, 1.5, 1.78, 2.4])(
    'the fitted overview frames the machine completely at aspect %s',
    (aspect) => {
      const f = frame(fitOverview(aspect), aspect)
      expect(Math.max(...f.xs.map(Math.abs))).toBeLessThanOrEqual(1)
      expect(Math.max(...f.ys.map(Math.abs))).toBeLessThanOrEqual(1)
    },
  )

  it.each([1.0, 1.5, 2.4])(
    'the fitted overview fills the limiting dimension of the viewport at aspect %s',
    (aspect) => {
      const f = frame(fitOverview(aspect), aspect)
      // normalised device coordinates span 2 in each axis: the machine must use at least 80% of the tighter one
      expect(Math.max(f.width, f.height) / 2).toBeGreaterThan(0.8)
    },
  )

  it('keeps the viewing direction and target when it pulls back', () => {
    const wide = fitOverview(2.4)
    const narrow = fitOverview(1.0)
    expect(narrow.target).toEqual(OVERVIEW_POSE.target)
    const ratio = (a: number[], b: number[]) => (a[1] - b[1]) / (a[2] - b[2])
    expect(ratio(narrow.position, narrow.target)).toBeCloseTo(ratio(wide.position, wide.target), 4)
    expect(narrow.position[2]).toBeGreaterThan(wide.position[2])
  })
})
