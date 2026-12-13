import * as THREE from 'three'
import { describe, expect, it } from 'vitest'
import { Builder } from './build'

describe('static geometry builder', () => {
  it('merges everything of one material into a single geometry', () => {
    const b = new Builder()
    for (let i = 0; i < 20; i++) b.box('alu', [i, 0, 0], [0.2, 0.2, 0.2])
    b.cyl('graphite', [0, 1, 0], 0.1, 0.4)
    const out = b.finish()

    expect(out.map(([k]) => k).sort()).toEqual(['alu', 'graphite'])
    const alu = out.find(([k]) => k === 'alu')![1]
    expect(alu.getAttribute('position').count).toBe(20 * 36) // 12 triangles per box, non-indexed
  })

  it('bevels only parts large enough for the bevel to show (keeps triangle counts low for software renderers)', () => {
    const small = new Builder().box('alu', [0, 0, 0], [0.03, 0.03, 0.03], 0.01).finish()[0][1]
    const large = new Builder().box('alu', [0, 0, 0], [1, 1, 1], 0.05).finish()[0][1]

    expect(small.getAttribute('position').count).toBe(36)
    expect(large.getAttribute('position').count).toBeGreaterThan(36)
  })

  it('places and orients extrusions along the requested axis', () => {
    const g = new Builder().extrusion('alu', [0, 0, 0], 2, 'x', 0.2).finish()[0][1]
    g.computeBoundingBox()
    const size = g.boundingBox!.getSize(new THREE.Vector3())
    expect(size.x).toBeCloseTo(2, 3)
    expect(size.y).toBeCloseTo(0.2, 3)
    expect(size.z).toBeCloseTo(0.2, 3)
  })

  it('scales panel UVs to world size so mesh texture cells stay constant', () => {
    const g = new Builder().panel('mesh', [0, 0, 0], 3, 1.5, 'z', 0.15).finish()[0][1]
    const uv = g.getAttribute('uv')
    let maxU = 0
    let maxV = 0
    for (let i = 0; i < uv.count; i++) {
      maxU = Math.max(maxU, uv.getX(i))
      maxV = Math.max(maxV, uv.getY(i))
    }
    expect(maxU).toBeCloseTo(20)
    expect(maxV).toBeCloseTo(10)
  })

  it('keeps only position, normal and uv so differently built parts can be merged', () => {
    const g = new Builder()
      .box('alu', [0, 0, 0], [1, 1, 1], 0.05)
      .tube(
        'alu',
        [
          [0, 0, 0],
          [1, 0, 0],
          [1, 1, 0],
        ],
        0.02,
      )
      .finish()[0][1]
    expect(Object.keys(g.attributes).sort()).toEqual(['normal', 'position', 'uv'])
  })
})
