import { describe, expect, it } from 'vitest'
import {
  DEFAULT_LAYOUT,
  MM,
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
})
