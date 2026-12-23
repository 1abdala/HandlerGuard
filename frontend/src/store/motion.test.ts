import { describe, expect, it } from 'vitest'
import { makeMotion, makeSnapshot } from '../test/fixtures'
import type { MotionFrame } from '../types/machine'
import { MotionPlayer } from './motion'

/** The arm leaves a station: straight up, then sideways, then straight down (0.1 s ticks). */
const PATH: Array<[number, number]> = [
  [240, 78],
  [240, 40],
  [240, 0],
  [320, 0],
  [400, 0],
  [480, 0],
  [480, 40],
  [480, 78],
]
const frame = (i: number, extra: Partial<MotionFrame> = {}) => {
  const [armX, armZ] = PATH[Math.min(i, PATH.length - 1)]
  return makeMotion({ t: i / 10, armX, armZ, ...extra })
}

describe('motion playback', () => {
  it('follows the recorded path at 8x instead of cutting straight across it', () => {
    const p = new MotionPlayer()
    p.push(makeSnapshot({ simTime: 0, speedMultiplier: 8, motion: [frame(0)] }))
    // the whole move arrives in one snapshot
    p.push(makeSnapshot({ simTime: 0.7, speedMultiplier: 8, motion: PATH.map((_, i) => frame(i)).slice(1) }))
    p.push(
      makeSnapshot({
        simTime: 2.5,
        speedMultiplier: 8,
        motion: Array.from({ length: 18 }, (_, i) => frame(i + 8)),
      }),
    )
    let sideways = 0
    for (let i = 0; i < 200; i++) {
      const m = p.advance(1 / 240)!
      if (m.armX > 241 && m.armX < 479) {
        sideways++
        expect(m.armZ).toBeCloseTo(0)
      }
    }
    expect(sideways).toBeGreaterThan(0)
    expect(p.pose!.armX).toBe(480)
  })

  it('ends exactly on the simulator position when the machine is paused', () => {
    const p = new MotionPlayer()
    p.push(makeSnapshot({ simTime: 0, motion: [frame(0)] }))
    p.push(makeSnapshot({ simTime: 0.4, mode: 'Paused', motion: [1, 2, 3, 4].map((i) => frame(i)) }))
    for (let i = 0; i < 60; i++) p.advance(1 / 60)
    expect(p.pose).toMatchObject({ t: 0.4, armX: 400, armZ: 0 })
  })

  it('keeps devices on the tray and leaves a sorted device where it came to rest', () => {
    const p = new MotionPlayer()
    const tray = (offsetX: number) => ({ trayNumber: 1, offsetX, offsetY: 0, remaining: 1, capacity: 12 })
    const inTray = { id: 'A', location: 'Tray' as const, status: 'Queued' as const, x: 10, y: 0, z: 10 }
    const moving = {
      id: 'B',
      location: 'PassBin' as const,
      status: 'Passed' as const,
      x: 658,
      y: 92,
      z: -6,
      tilt: 0,
    }
    p.push(makeSnapshot({ simTime: 0, tray: tray(0), devices: [inTray], motion: [frame(0)] }))
    p.push(
      makeSnapshot({
        simTime: 0.8,
        tray: tray(20),
        devices: [{ ...inTray, x: 30 }],
        motion: [frame(1, { device: moving }), ...[2, 3, 4, 5, 6, 7, 8].map((i) => frame(i, { trayX: 20 }))],
      }),
    )
    while (p.pose!.t < 0.35) p.advance(1 / 60)
    expect(p.device('A')!.x).toBeCloseTo(30)
    expect(p.device('B')).toMatchObject({ x: 658, z: -6 })
    expect(p.device('nope')).toBeNull()
  })

  it('starts over after a reset and jumps when it fell far behind', () => {
    const p = new MotionPlayer()
    p.push(makeSnapshot({ simTime: 50, motion: [makeMotion({ t: 50 })] }))
    p.push(makeSnapshot({ sessionNumber: 2, simTime: 0, motion: [frame(0)] }))
    expect(p.pose!.t).toBe(0)
    p.push(makeSnapshot({ sessionNumber: 2, simTime: 30, motion: [makeMotion({ t: 30 })] }))
    p.advance(0.01)
    expect(p.pose!.t).toBeGreaterThan(29)
  })

  it('does not pile up data while nothing is drawn', () => {
    const p = new MotionPlayer()
    for (let i = 0; i < 5000; i++)
      p.push(makeSnapshot({ simTime: i / 10, motion: [makeMotion({ t: i / 10 })] }))
    expect((p as unknown as { frames: unknown[] }).frames.length).toBeLessThan(100)
    expect(p.advance(0.016)!.t).toBeGreaterThan(494)
  })
})
