import { Html } from '@react-three/drei'
import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { getAssets } from '../assets'
import type { Builder } from '../build'
import { ARM_BEAM_Y, DECK_Y, FRAME_X, FRAME_Z, type Layout, TOP_Y, toSceneX } from '../layout'
import { sceneProbe } from '../sceneProbe'
import { ContactShadow } from '../Studio'
import { metalness } from '../quality'
import { Static } from './Static'

const X = FRAME_X
const Z = FRAME_Z

/** Yellow-framed black-mesh safety guard in the plane x = `x`, spanning y0..y1. */
function endGuard(b: Builder, x: number, y0: number, y1: number): void {
  const t = 0.07
  const z0 = -1.65
  const z1 = 1.65
  const h = y1 - y0
  const w = z1 - z0
  const cy = (y0 + y1) / 2
  b.box('yellow', [x, y0 + t / 2, 0], [t, t, w], 0.01)
  b.box('yellow', [x, y1 - t / 2, 0], [t, t, w], 0.01)
  b.box('yellow', [x, cy, z0 + t / 2], [t, h, t], 0.01)
  b.box('yellow', [x, cy, z1 - t / 2], [t, h, t], 0.01)
  b.panel('mesh', [x, cy, 0], w - 2 * t, h - 2 * t, 'x', 0.15)
}

/** Cabinet, deck, aluminium extrusion frame, enclosure panels, guards, gantry beam and drive. */
function buildFrame(b: Builder): void {
  // ---- lower cabinet -------------------------------------------------------------------------------------------
  b.box('graphite', [0, -1.31, 0], [9.5, 1.38, 3.9], 0.04)
  b.box('graphite', [0, -2.06, 0], [9.2, 0.12, 3.6], 0.02)
  for (const sx of [-1, 1]) {
    for (const sz of [-1, 1]) b.cyl('aluDark', [sx * 4.3, -2.16, sz * 1.6], 0.08, 0.12, 'y', 20)
    b.box('white', [sx * 4.765, -1.31, 0], [0.025, 1.3, 3.6], 0.01)
  }
  const doorX = [-3.45, -1.15, 1.15, 3.45]
  for (const dx of doorX) {
    b.box('white', [dx, -1.31, 1.965], [2.22, 1.26, 0.03], 0.014)
    b.box('alu', [dx + (dx < 0 ? 0.95 : -0.95), -1.31, 2.0], [0.03, 0.3, 0.035], 0.012)
  }
  for (let i = 0; i < 9; i++) b.box('black', [3.45, -1.78 + i * 0.1, 1.985], [1.4, 0.03, 0.02], 0.005)
  // ---- deck plate ----------------------------------------------------------------------------------------------
  b.box('aluDark', [0, DECK_Y - 0.035, 0], [9.5, 0.07, 3.9], 0.012)
  b.panel('hazard', [0, DECK_Y + 0.004, 1.76], 9.46, 0.34, 'y', 0.34)
  // ---- extrusion frame -----------------------------------------------------------------------------------------
  const postLen = TOP_Y - DECK_Y
  for (const sx of [-1, 1]) {
    for (const sz of [-1, 1]) {
      b.extrusion('alu', [sx * X, (DECK_Y + TOP_Y) / 2, sz * Z], postLen, 'y', 0.22)
      b.box('aluDark', [sx * X, DECK_Y + 0.02, sz * Z], [0.36, 0.04, 0.36], 0.01)
      b.box('aluDark', [sx * X, TOP_Y + 0.01, sz * Z], [0.24, 0.02, 0.24], 0.006)
    }
    // top and mid rails running front to back
    b.extrusion('alu', [sx * X, TOP_Y - 0.09, 0], 2 * Z - 0.22, 'z', 0.18)
    b.extrusion('alu', [sx * X, ARM_BEAM_Y, 0], 2 * Z - 0.22, 'z', 0.18)
    // top rails running left to right
    b.extrusion('alu', [0, TOP_Y - 0.09, sx * Z], 2 * X - 0.22, 'x', 0.18)
  }
  // ---- rear enclosure ------------------------------------------------------------------------------------------
  for (const cx of [-3.0, 0, 3.0]) {
    b.box('white', [cx, 0.5, -1.68], [2.9, 2.0, 0.04], 0.015)
    b.box('graphite', [cx, 2.0, -1.68], [2.9, 0.84, 0.04], 0.015)
    for (let i = 0; i < 6; i++) b.box('black', [cx, 1.78 + i * 0.1, -1.655], [2.2, 0.025, 0.01], 0.004)
  }
  b.box('grey', [0, -0.4, -1.55], [8.8, 0.16, 0.14], 0.012)
  for (let i = 0; i < 44; i++) b.box('black', [-4.3 + i * 0.2, -0.4, -1.478], [0.09, 0.1, 0.006], 0.002)
  // ---- end guards (conveyor openings stay clear below y = 0.6) -------------------------------------------------
  for (const sx of [-1, 1]) {
    endGuard(b, sx * X, 0.6, 1.68)
    endGuard(b, sx * X, 1.92, 2.4)
  }
  // ---- safety light curtain across the open operator side ------------------------------------------------------
  for (const sx of [-1, 1]) {
    const x = sx * 4.27
    b.box('graphite', [x, 0.6, 1.72], [0.06, 2.2, 0.06], 0.012)
    b.box('yellow', [x, -0.5, 1.72], [0.075, 0.1, 0.075], 0.012)
    b.box('yellow', [x, 1.7, 1.72], [0.075, 0.1, 0.075], 0.012)
    b.box('black', [x - sx * 0.032, 0.6, 1.72], [0.005, 2.0, 0.022], 0.002)
  }
  // ---- gantry X axis: beam, linear rails, end caps, servo drive ------------------------------------------------
  b.box('alu', [0, ARM_BEAM_Y, 0], [8.96, 0.34, 0.46], 0.025)
  for (const dy of [-0.09, 0.09]) b.box('steel', [0, ARM_BEAM_Y + dy, 0.24], [8.8, 0.03, 0.03], 0.006)
  b.box('graphite', [-4.485, ARM_BEAM_Y, 0], [0.04, 0.37, 0.5], 0.01)
  b.box('graphite', [4.485, ARM_BEAM_Y, 0], [0.04, 0.37, 0.5], 0.01)
  b.box('grey', [0, ARM_BEAM_Y + 0.25, -0.12], [8.5, 0.12, 0.16], 0.012)
  for (let i = 0; i < 40; i++)
    b.box('black', [-4.1 + i * 0.21, ARM_BEAM_Y + 0.311, -0.12], [0.09, 0.004, 0.11], 0.001)
  b.cyl('graphite', [4.05, ARM_BEAM_Y, -0.5], 0.15, 0.34, 'z', 28)
  b.cyl('aluDark', [4.05, ARM_BEAM_Y, -0.3], 0.18, 0.04, 'z', 28)
  b.box('graphite', [4.05, ARM_BEAM_Y, -0.72], [0.24, 0.24, 0.1], 0.02)
  b.cyl('black', [4.05, ARM_BEAM_Y, -0.8], 0.04, 0.12, 'z', 12)
}

function Badge() {
  const map = getAssets().badge
  return (
    <mesh position={[-3.45, -0.98, 1.982]} raycast={() => null}>
      <planeGeometry args={[1.3, 0.325]} />
      <meshStandardMaterial map={map} roughness={0.5} metalness={0.2} />
    </mesh>
  )
}

/** Three-colour signal tower. It only reports what the simulator reports: red = a Fault, amber = a Warning, green = running. */
function StackLight() {
  const red = useRef<THREE.MeshStandardMaterial>(null)
  const amber = useRef<THREE.MeshStandardMaterial>(null)
  const green = useRef<THREE.MeshStandardMaterial>(null)

  useFrame(({ clock }) => {
    const snap = getLatestSnapshot()
    if (!snap || !red.current || !amber.current || !green.current) return
    const fault = snap.state === 'Faulted' || snap.components.some((c) => c.status === 'Fault')
    const warn = !fault && snap.components.some((c) => c.status === 'Warning')
    const run = !fault && snap.mode === 'Running' && snap.state !== 'Idle' && snap.state !== 'Recovering'
    const blink = 0.55 + 0.45 * Math.sin(clock.elapsedTime * 7)
    red.current.emissiveIntensity = fault ? 1.2 + blink : 0.04
    amber.current.emissiveIntensity = warn || snap.state === 'Recovering' ? 1.6 : 0.04
    green.current.emissiveIntensity = run ? 1.5 : 0.04
    sceneProbe.signal = fault ? 'red' : warn || snap.state === 'Recovering' ? 'amber' : run ? 'green' : 'off'
  })

  const lens = (y: number, color: string, ref: React.Ref<THREE.MeshStandardMaterial>) => (
    <mesh position={[0, y, 0]} castShadow>
      <cylinderGeometry args={[0.075, 0.075, 0.12, 24]} />
      <meshStandardMaterial
        ref={ref}
        color={color}
        emissive={color}
        emissiveIntensity={0.04}
        roughness={0.35}
        transparent
        opacity={0.95}
      />
    </mesh>
  )
  return (
    <group position={[X, TOP_Y + 0.02, -Z]} scale={1.4}>
      <mesh position={[0, 0.18, 0]} castShadow>
        <cylinderGeometry args={[0.03, 0.03, 0.36, 12]} />
        <meshStandardMaterial color="#9aa1a9" metalness={metalness(0.9)} roughness={0.35} />
      </mesh>
      <mesh position={[0, 0.38, 0]}>
        <cylinderGeometry args={[0.085, 0.085, 0.03, 24]} />
        <meshStandardMaterial color="#25282d" metalness={0.5} roughness={0.5} />
      </mesh>
      {lens(0.455, '#22c55e', green)}
      {lens(0.585, '#ffb020', amber)}
      {lens(0.715, '#ff3b30', red)}
      <mesh position={[0, 0.79, 0]}>
        <cylinderGeometry args={[0.07, 0.085, 0.03, 24]} />
        <meshStandardMaterial color="#25282d" metalness={0.5} roughness={0.5} />
      </mesh>
    </group>
  )
}

/** Static structure: cabinet, deck, frame, enclosure and station name plates. */
export function MachineFrame({ layout }: { layout: Layout }) {
  const stations: Array<{ x: number; label: string }> = [
    { x: toSceneX(layout.trayX), label: 'Input tray' },
    { x: toSceneX(layout.stageX), label: 'Positioning + vision' },
    { x: toSceneX(layout.socketX), label: 'Test socket' },
    { x: toSceneX(layout.gateX), label: 'Sort / output' },
  ]
  return (
    <group name="frame">
      <Static build={buildFrame} />
      <Badge />
      <StackLight />
      <ContactShadow position={[0, DECK_Y + 0.006, 0]} size={[9.2, 3.5]} opacity={0.18} />
      {stations.map((s) => (
        <Html
          key={s.label}
          position={[s.x, DECK_Y + 0.02, 1.22]}
          center
          zIndexRange={[20, 0]}
          style={{ pointerEvents: 'none' }}
        >
          <div className="scene-label">{s.label}</div>
        </Html>
      ))}
    </group>
  )
}
