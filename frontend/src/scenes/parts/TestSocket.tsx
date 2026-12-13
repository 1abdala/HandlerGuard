import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import type { Builder } from '../build'
import { DECK_Y, type Layout, WORK_Y, componentBounds, toSceneX } from '../layout'
import { metalness } from '../quality'
import { sceneProbe } from '../sceneProbe'
import { ContactShadow } from '../Studio'
import { Static } from './Static'
import { StatusMarker } from './StatusMarker'

const LID_OPEN = 1.3
const HINGE_Y = 0.13
const HINGE_Z = -0.46

/** Test head: pedestal, interface board, stiffener, socket body, contacts, hinge brackets and cabling. */
function buildHead(b: Builder): void {
  b.box('graphite', [0, -0.385, 0], [1.5, 0.33, 1.5], 0.025)
  b.box('aluDark', [0, -0.215, 0], [1.4, 0.03, 1.4], 0.01)
  b.box('pcb', [0, -0.185, 0], [1.2, 0.03, 1.2], 0.006)
  for (let i = 0; i < 9; i++) b.box('brass', [-0.5 + i * 0.125, -0.168, 0.58], [0.05, 0.004, 0.014], 0.001)
  b.box('alu', [0, -0.095, 0], [0.96, 0.15, 0.96], 0.012)
  b.box('black', [0, 0.0288, 0], [0.76, 0.1075, 0.76], 0.014)
  b.box('graphite', [0, WORK_Y - 0.0012, 0], [0.5, 0.004, 0.5], 0.004)
  for (let i = 0; i < 16; i++) {
    b.box(
      'brass',
      [((i % 4) - 1.5) * 0.12, WORK_Y + 0.005, (Math.floor(i / 4) - 1.5) * 0.12],
      [0.028, 0.01, 0.028],
      0.004,
    )
  }
  for (const sx of [-1, 1])
    for (const sz of [-1, 1]) b.cyl('steel', [sx * 0.43, -0.015, sz * 0.43], 0.025, 0.02, 'y', 14)
  // hinge brackets
  for (const sx of [-1, 1]) b.box('alu', [sx * 0.46, 0.07, HINGE_Z - 0.03], [0.1, 0.16, 0.1], 0.012)
  // cable looms to the test head
  b.tube(
    'black',
    [
      [-0.55, -0.18, -0.55],
      [-0.75, -0.3, -0.95],
      [-0.5, -0.5, -1.35],
      [-0.5, -0.5, -1.6],
    ],
    0.016,
    24,
  )
  b.tube(
    'black',
    [
      [-0.35, -0.18, -0.58],
      [-0.5, -0.32, -1.0],
      [-0.2, -0.5, -1.4],
      [-0.2, -0.5, -1.6],
    ],
    0.016,
    24,
  )
}

/** Hinged pressure lid: the part whose angle and tint follow the simulator. */
function buildLidDetail(b: Builder): void {
  for (let i = 0; i < 7; i++) b.box('alu', [(i - 3) * 0.105, 0.135, 0.46], [0.04, 0.08, 0.7], 0.004)
  b.cyl('steel', [0, 0, 0], 0.03, 0.94, 'x', 16)
  b.box('alu', [0, 0.015, 0.46], [0.3, 0.05, 0.3], 0.01)
}

/** Test socket with a hinged lid. The lid angle and tint are driven by the simulator's lid/test state. */
export function TestSocket({ layout }: { layout: Layout }) {
  const x = toSceneX(layout.socketX)
  const hinge = useRef<THREE.Group>(null)
  const lidMat = useRef<THREE.MeshStandardMaterial>(null)
  const led = useRef<THREE.MeshStandardMaterial>(null)
  const angle = useRef(LID_OPEN)
  const focusOn = useMachineStore((s) => s.focusOn)
  const bounds = componentBounds('TestSocket', layout)

  useFrame(({ clock }, dt) => {
    const snap = getLatestSnapshot()
    if (!snap || !hinge.current) return
    angle.current = THREE.MathUtils.damp(angle.current, snap.socketLidClosed ? 0 : LID_OPEN, 10, dt)
    hinge.current.rotation.x = -angle.current
    sceneProbe.lidAngle = angle.current

    const test = snap.telemetry.testStatus
    const pulse = 0.5 + 0.5 * Math.sin(clock.elapsedTime * 8)
    const tint =
      test === 'InProgress'
        ? '#ffb020'
        : test === 'Pass'
          ? '#22c55e'
          : test === 'Fail'
            ? '#ff3b30'
            : '#000000'
    if (lidMat.current) {
      lidMat.current.emissive.set(tint)
      lidMat.current.emissiveIntensity = test === 'InProgress' ? 0.2 + 0.6 * pulse : test === 'None' ? 0 : 0.4
    }
    if (led.current) {
      led.current.emissive.set(test === 'None' ? '#3a4a5e' : tint)
      led.current.emissiveIntensity = test === 'None' ? 0.2 : 1.6
    }
  })

  return (
    <group position={[x, 0, 0]} onClick={(e) => (e.stopPropagation(), focusOn('TestSocket'))}>
      <Static build={buildHead} pickable />
      <mesh position={[0.52, 0.0, 0.5]} rotation={[Math.PI / 2, 0, 0]}>
        <cylinderGeometry args={[0.03, 0.03, 0.02, 16]} />
        <meshStandardMaterial ref={led} color="#222" emissive="#3a4a5e" emissiveIntensity={0.2} />
      </mesh>
      {/* Lid hinges about the rear edge. */}
      <group ref={hinge} position={[0, HINGE_Y, HINGE_Z]} rotation={[-LID_OPEN, 0, 0]}>
        <mesh position={[0, 0.075, 0.46]} castShadow>
          <boxGeometry args={[0.9, 0.08, 0.9]} />
          <meshStandardMaterial ref={lidMat} color="#30343a" metalness={metalness(0.55)} roughness={0.45} />
        </mesh>
        <Static build={buildLidDetail} pickable />
      </group>
      <ContactShadow position={[0, DECK_Y + 0.012, 0]} size={[2.2, 2.2]} opacity={0.3} />
      <StatusMarker
        id="TestSocket"
        bounds={{ ...bounds, center: [0, bounds.center[1], bounds.center[2]] }}
        tag={false}
        lamp={[0.52, -0.42, 0.77]}
      />
    </group>
  )
}
