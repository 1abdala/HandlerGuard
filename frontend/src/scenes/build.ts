import * as THREE from 'three'
import { RoundedBoxGeometry } from 'three/examples/jsm/geometries/RoundedBoxGeometry.js'
import { mergeGeometries } from 'three/examples/jsm/utils/BufferGeometryUtils.js'
import type { MatKey } from './assets'

export type V3 = [number, number, number]
export type Axis = 'x' | 'y' | 'z'

const TMP = new THREE.Object3D()

/** T-slot aluminium extrusion profile (outer contour with four slots and a centre bore), size in scene units. */
function extrusionShape(size: number): THREE.Shape {
  const h = size / 2
  const a = size * 0.1
  const b = size * 0.2
  const d1 = size * 0.07
  const d2 = size * 0.08
  // One side (+y edge, left to right) with its T-slot, then rotated 90 degrees for the other three.
  const side: Array<[number, number]> = [
    [-h, h],
    [-a, h],
    [-a, h - d1],
    [-b, h - d1],
    [-b, h - d1 - d2],
    [b, h - d1 - d2],
    [b, h - d1],
    [a, h - d1],
    [a, h],
  ]
  const pts: THREE.Vector2[] = []
  for (let k = 0; k < 4; k++) {
    const c = Math.cos((-k * Math.PI) / 2)
    const s = Math.sin((-k * Math.PI) / 2)
    for (const [x, y] of side) pts.push(new THREE.Vector2(x * c - y * s, x * s + y * c))
  }
  const shape = new THREE.Shape(pts)
  const hole = new THREE.Path()
  hole.absarc(0, 0, size * 0.13, 0, Math.PI * 2, true)
  shape.holes.push(hole)
  return shape
}

/**
 * Collects static geometry grouped by material and merges it into one BufferGeometry per material, so a large
 * machine costs a handful of draw calls instead of hundreds.
 */
export class Builder {
  private readonly parts = new Map<MatKey, THREE.BufferGeometry[]>()

  private push(m: MatKey, g: THREE.BufferGeometry, c: V3, rot?: V3): this {
    TMP.position.set(...c)
    TMP.rotation.set(...(rot ?? [0, 0, 0]))
    TMP.updateMatrix()
    g.applyMatrix4(TMP.matrix)
    const list = this.parts.get(m) ?? []
    list.push(g)
    this.parts.set(m, list)
    return this
  }

  /** Box centred on `c`; `r` rounds the edges (radius in scene units). */
  box(m: MatKey, c: V3, s: V3, r = 0, rot?: V3): this {
    // Bevels cost triangles (software renderers choke on them), so only parts big enough for the bevel to be seen get one.
    const smallest = Math.min(...s)
    const rr = Math.min(r, smallest / 2 - 1e-4)
    const bevelled = rr > 0.002 && smallest >= 0.05
    const g = bevelled
      ? new RoundedBoxGeometry(s[0], s[1], s[2], smallest > 0.3 ? 2 : 1, rr)
      : new THREE.BoxGeometry(...s)
    return this.push(m, g, c, rot)
  }

  /** Cylinder (cone if `rTop` differs) whose axis runs along `axis`. */
  cyl(m: MatKey, c: V3, radius: number, height: number, axis: Axis = 'y', seg = 24, rTop?: number): this {
    const g = new THREE.CylinderGeometry(rTop ?? radius, radius, height, seg)
    if (axis === 'x') g.rotateZ(Math.PI / 2)
    if (axis === 'z') g.rotateX(Math.PI / 2)
    return this.push(m, g, c)
  }

  /** T-slot extrusion of the given length along `axis`. */
  extrusion(m: MatKey, c: V3, length: number, axis: Axis, size = 0.2): this {
    const g = new THREE.ExtrudeGeometry(extrusionShape(size), { depth: length, bevelEnabled: false })
    g.translate(0, 0, -length / 2)
    if (axis === 'x') g.rotateY(Math.PI / 2)
    if (axis === 'y') g.rotateX(-Math.PI / 2)
    return this.push(m, g, c)
  }

  /** Round tube through the given points (cables, hoses). */
  tube(m: MatKey, points: V3[], radius: number, seg = 32): this {
    const curve = new THREE.CatmullRomCurve3(points.map((p) => new THREE.Vector3(...p)))
    return this.push(m, new THREE.TubeGeometry(curve, seg, radius, 8, false), [0, 0, 0])
  }

  /** Flat panel whose UVs are scaled to world size so a tiled texture keeps a constant cell size. */
  panel(m: MatKey, c: V3, w: number, h: number, normal: Axis, cell: number): this {
    const g = new THREE.PlaneGeometry(w, h)
    const uv = g.getAttribute('uv')
    for (let i = 0; i < uv.count; i++) uv.setXY(i, (uv.getX(i) * w) / cell, (uv.getY(i) * h) / cell)
    if (normal === 'x') g.rotateY(Math.PI / 2)
    if (normal === 'y') g.rotateX(-Math.PI / 2)
    return this.push(m, g, c)
  }

  /** Merged geometry per material. The caller owns (and must dispose) the returned geometries. */
  finish(): Array<[MatKey, THREE.BufferGeometry]> {
    const out: Array<[MatKey, THREE.BufferGeometry]> = []
    for (const [m, list] of this.parts) {
      const flat = list.map((g) => {
        const n = g.index ? g.toNonIndexed() : g
        for (const name of Object.keys(n.attributes)) {
          if (name !== 'position' && name !== 'normal' && name !== 'uv') n.deleteAttribute(name)
        }
        if (n !== g) g.dispose()
        return n
      })
      const merged = mergeGeometries(flat, false)
      flat.forEach((g) => g.dispose())
      if (merged) out.push([m, merged])
    }
    return out
  }
}
