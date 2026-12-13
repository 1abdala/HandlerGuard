import { useFrame } from '@react-three/fiber'
import { useCallback, useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import type { Builder } from '../build'
import { DECK_Y, type Layout, MM, WORK_Y, componentBounds, toSceneX } from '../layout'
import { sceneProbe } from '../sceneProbe'
import { ContactShadow } from '../Studio'
import { Static } from './Static'
import { StatusMarker } from './StatusMarker'

/** Fixed part of the tray station: pedestal, X guide rails, drive motor and the tray magazine behind it. */
function buildTrayBase(b: Builder): void {
  b.box('graphite', [0, -0.385, 0], [2.1, 0.33, 1.55], 0.025)
  b.box('aluDark', [0, -0.205, 0], [2.0, 0.03, 1.45], 0.01)
  for (const sz of [-1, 1]) {
    b.box('steel', [0, -0.175, sz * 0.58], [1.9, 0.03, 0.04], 0.006)
    for (const ex of [-0.95, 0.95]) b.box('graphite', [ex, -0.18, sz * 0.58], [0.06, 0.06, 0.1], 0.01)
  }
  b.cyl('steel', [0, -0.165, 0], 0.03, 1.9, 'x', 14)
  b.cyl('graphite', [1.17, -0.17, 0], 0.11, 0.32, 'x', 28)
  b.cyl('aluDark', [1.0, -0.17, 0], 0.125, 0.04, 'x', 28)
  b.box('black', [1.18, -0.05, 0.0], [0.07, 0.06, 0.06], 0.01)
  b.tube(
    'black',
    [
      [1.2, -0.05, 0],
      [1.3, -0.2, -0.3],
      [1.1, -0.45, -0.7],
      [0.8, -0.52, -1.5],
    ],
    0.012,
    24,
  )
  // tray magazine: four extrusion columns, lift platform and a stack of ESD trays
  for (const sx of [-1, 1]) {
    for (const z of [-0.96, -1.64]) b.extrusion('alu', [sx * 0.52, 0.425, z], 1.05, 'y', 0.07)
  }
  b.box('alu', [0, -0.2, -1.3], [1.0, 0.04, 0.7], 0.01)
  for (let i = 0; i < 6; i++) {
    b.box('tray', [0, -0.14 + i * 0.075, -1.3], [0.9, 0.04, 0.58], 0.008)
    b.box('tray', [0, -0.12 + i * 0.075, -1.3], [0.78, 0.015, 0.46], 0.004)
  }
  b.box('aluDark', [0, 0.95, -0.96], [1.12, 0.05, 0.07], 0.01)
  b.box('aluDark', [0, 0.95, -1.64], [1.12, 0.05, 0.07], 0.01)
}

/** X stage: the plate that travels with the X offset reported by the simulator. */
function buildXStage(b: Builder): void {
  b.box('alu', [0, -0.115, 0], [1.7, 0.05, 1.35], 0.012)
  for (const sz of [-1, 1])
    for (const sx of [-1, 1]) b.box('graphite', [sx * 0.55, -0.152, sz * 0.58], [0.18, 0.04, 0.1], 0.01)
  for (const sx of [-1, 1]) b.box('steel', [sx * 0.52, -0.07, 0], [0.035, 0.035, 1.1], 0.006)
  b.cyl('graphite', [0, -0.07, 0.78], 0.085, 0.26, 'z', 24)
  b.cyl('aluDark', [0, -0.07, 0.64], 0.1, 0.03, 'z', 24)
}

/** Y stage and tray carrier: travels with the Y offset on top of the X stage. */
function buildYStage(b: Builder, capacity: number): void {
  b.box('alu', [0, -0.025, 0], [1.5, 0.05, 1.05], 0.012)
  for (const sx of [-1, 1])
    for (const sz of [-1, 1]) {
      b.box('graphite', [sx * 0.52, -0.07, sz * 0.4], [0.1, 0.04, 0.16], 0.01)
      b.cyl('steel', [sx * 0.62, 0.015, sz * 0.4], 0.025, 0.03, 'y', 14)
    }
  b.box('alu', [0, 0.056, 0], [1.3, 0.0525, 1.0], 0.012)
  // ESD tray: frame and pocket ribs (pocket pitch matches the simulator's 22 mm device pitch)
  const cols = 4
  const rows = Math.ceil(capacity / cols)
  const w = cols * 0.22
  const d = rows * 0.22
  b.box('tray', [0, WORK_Y + 0.008, 0], [w + 0.1, 0.016, d + 0.1], 0.006)
  for (let i = 0; i <= cols; i++)
    b.box('tray', [(i - cols / 2) * 0.22, WORK_Y + 0.02, 0], [0.024, 0.014, d + 0.02], 0.003)
  for (let j = 0; j <= rows; j++)
    b.box('tray', [0, WORK_Y + 0.02, (j - rows / 2) * 0.22], [w + 0.02, 0.014, 0.024], 0.003)
  // clamps and datum pins
  for (const sx of [-1, 1]) b.box('graphite', [sx * 0.585, WORK_Y + 0.025, 0], [0.07, 0.05, 0.3], 0.01)
  for (const sz of [-1, 1]) b.cyl('brass', [-0.42, WORK_Y + 0.02, sz * 0.5], 0.018, 0.04, 'y', 12)
}

/** Tray shuttle: X and Y stages slide so the next device sits under the pick position (offsets come from the simulator). */
export function InputTray({ layout }: { layout: Layout }) {
  const xStage = useRef<THREE.Group>(null)
  const yStage = useRef<THREE.Group>(null)
  const current = useRef({ x: 0, y: 0 })
  const focusOn = useMachineStore((s) => s.focusOn)
  const base = toSceneX(layout.trayX)
  const capacity = layout.trayCapacity
  const buildY = useCallback((b: Builder) => buildYStage(b, capacity), [capacity])
  const bounds = componentBounds('InputTray', layout)

  useFrame((_, dt) => {
    const snap = getLatestSnapshot()
    if (!snap || !xStage.current || !yStage.current) return
    current.current.x = THREE.MathUtils.damp(current.current.x, snap.tray.offsetX, 24, dt)
    current.current.y = THREE.MathUtils.damp(current.current.y, snap.tray.offsetY, 24, dt)
    xStage.current.position.x = current.current.x * MM
    yStage.current.position.z = current.current.y * MM
    sceneProbe.trayOffsetXmm = current.current.x
  })

  return (
    <group position={[base, 0, 0]} onClick={(e) => (e.stopPropagation(), focusOn('InputTray'))}>
      <Static build={buildTrayBase} pickable />
      <group ref={xStage}>
        <Static build={buildXStage} pickable />
        <group ref={yStage}>
          <Static build={buildY} pickable />
        </group>
      </group>
      <ContactShadow position={[0, DECK_Y + 0.012, 0]} size={[2.9, 2.4]} opacity={0.3} />
      <StatusMarker
        id="InputTray"
        bounds={{ ...bounds, center: [0, bounds.center[1], bounds.center[2]] }}
        tag={false}
        lamp={[0.85, -0.42, 1.06]}
      />
    </group>
  )
}
