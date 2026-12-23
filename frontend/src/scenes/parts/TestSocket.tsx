import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { useMachineStore } from '../../store/machineStore'
import { motion } from '../../store/motion'
import type { Builder } from '../build'
import {
  CONTACTOR_PARK_Z,
  DECK_Y,
  type Layout,
  PLUNGER_STROKE,
  PUSHER_Y,
  WORK_Y,
  componentBounds,
  toSceneX,
} from '../layout'
import { metalness } from '../quality'
import { sceneProbe } from '../sceneProbe'
import { ContactShadow } from '../Studio'
import { Static } from './Static'
import { StatusMarker } from './StatusMarker'

/** Height of the contactor housing. Its top stays below a device carried past by the raised arm. */
const HOUSING_Y = 0.66
const PLATE_TOP = PUSHER_Y + 0.085
const ROD_TOP = HOUSING_Y - 0.04

/** Test head: pedestal, interface board, stiffener, socket body, contacts and cabling. */
function buildHead(b: Builder): void {
  b.box('graphite', [0, -0.385, 0], [1.5, 0.33, 1.5], 0.025)
  b.box('aluDark', [0, -0.215, 0], [1.4, 0.03, 1.4], 0.01)
  b.box('pcb', [0, -0.185, 0], [1.2, 0.03, 1.2], 0.006)
  for (let i = 0; i < 9; i++) b.box('brass', [-0.5 + i * 0.125, -0.168, 0.58], [0.05, 0.004, 0.014], 0.001)
  b.box('alu', [0, -0.095, 0], [0.96, 0.15, 0.96], 0.012)
  b.box('black', [0, 0.0288, 0], [0.76, 0.1075, 0.76], 0.014)
  b.box('graphite', [0, WORK_Y - 0.0012, 0], [0.5, 0.004, 0.5], 0.004)
  // contact pins under the leads of the device
  for (let i = 0; i < 8; i++) {
    const o = -0.0675 + i * 0.0193
    for (const side of [-0.088, 0.088]) {
      b.box('brass', [o, WORK_Y + 0.004, side], [0.01, 0.01, 0.016])
      b.box('brass', [side, WORK_Y + 0.004, o], [0.016, 0.01, 0.01])
    }
  }
  for (const sx of [-1, 1])
    for (const sz of [-1, 1]) b.cyl('steel', [sx * 0.43, -0.015, sz * 0.43], 0.025, 0.02, 'y', 14)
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

/** Fixed tower behind the socket: two posts and the guide the contactor's ram runs in. */
function buildTower(b: Builder): void {
  const top = HOUSING_Y + 0.13
  for (const sx of [-1, 1]) {
    b.extrusion('alu', [sx * 0.2, (DECK_Y + top) / 2, -0.9], top - DECK_Y, 'y', 0.12)
    b.box('aluDark', [sx * 0.2, DECK_Y + 0.02, -0.9], [0.18, 0.04, 0.18], 0.01)
  }
  for (const dy of [-0.07, 0.07]) b.box('graphite', [0, HOUSING_Y + dy, -0.9], [0.5, 0.06, 0.18], 0.012)
}

/** Travelling part: the ram and the housing with the press cylinder. */
function buildContactor(b: Builder): void {
  b.box('steel', [0, HOUSING_Y, -0.58], [0.16, 0.06, 0.86], 0.008)
  b.box('graphite', [0, HOUSING_Y, 0], [0.36, 0.14, 0.34], 0.025)
  b.box('alu', [0, HOUSING_Y - 0.08, 0], [0.38, 0.025, 0.36], 0.008)
  b.cyl('alu', [0, HOUSING_Y + 0.08, 0], 0.08, 0.03, 'y', 24)
  b.cyl('brass', [0.12, HOUSING_Y + 0.08, 0.08], 0.016, 0.03, 'y', 10)
}

/** Plunger tip that presses the device into the contacts. */
function buildPusher(b: Builder): void {
  b.box('black', [0, PUSHER_Y + 0.02, 0], [0.12, 0.04, 0.12], 0.004)
}

const RODS: Array<[number, number, number]> = [
  [0, 0, 0.035],
  [-0.1, -0.1, 0.013],
  [-0.1, 0.1, 0.013],
  [0.1, -0.1, 0.013],
  [0.1, 0.1, 0.013],
]

/**
 * Test socket with its contactor. While the arm needs the socket the contactor is parked behind it; for the test it slides
 * forward and presses the device down. Its position and tint are driven by the simulator.
 */
export function TestSocket({ layout }: { layout: Layout }) {
  const x = toSceneX(layout.socketX)
  const contactor = useRef<THREE.Group>(null)
  const plunger = useRef<THREE.Group>(null)
  const rods = useRef<THREE.Group>(null)
  const plateMat = useRef<THREE.MeshStandardMaterial>(null)
  const led = useRef<THREE.MeshStandardMaterial>(null)
  const focusOn = useMachineStore((s) => s.focusOn)
  const bounds = componentBounds('TestSocket', layout)

  useFrame(({ clock }) => {
    const snap = motion.snapshot
    const pose = motion.pose
    if (!snap || !pose || !contactor.current || !plunger.current || !rods.current) return
    const lift = PLUNGER_STROKE * (1 - pose.contactorPress)
    contactor.current.position.z = CONTACTOR_PARK_Z * (1 - pose.contactorSlide)
    plunger.current.position.y = lift
    const rodLength = ROD_TOP - (PLATE_TOP + lift)
    rods.current.scale.y = rodLength
    rods.current.position.y = ROD_TOP - rodLength / 2
    sceneProbe.contactorSlide = pose.contactorSlide
    sceneProbe.contactorPress = pose.contactorPress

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
    if (plateMat.current) {
      plateMat.current.emissive.set(tint)
      plateMat.current.emissiveIntensity =
        pose.contactorSlide === 0 || test === 'None' ? 0 : test === 'InProgress' ? 0.2 + 0.6 * pulse : 0.4
    }
    if (led.current) {
      led.current.emissive.set(test === 'None' ? '#3a4a5e' : tint)
      led.current.emissiveIntensity = test === 'None' ? 0.2 : 1.6
    }
  })

  return (
    <group name="socket" position={[x, 0, 0]} onClick={(e) => (e.stopPropagation(), focusOn('TestSocket'))}>
      <Static build={buildHead} pickable />
      <mesh position={[0.52, 0.0, 0.5]} rotation={[Math.PI / 2, 0, 0]}>
        <cylinderGeometry args={[0.03, 0.03, 0.02, 16]} />
        <meshStandardMaterial ref={led} color="#222" emissive="#3a4a5e" emissiveIntensity={0.2} />
      </mesh>
      <group name="contactorBase">
        <Static build={buildTower} pickable />
      </group>
      <group ref={contactor} name="contactor" position={[0, 0, CONTACTOR_PARK_Z]}>
        <Static build={buildContactor} pickable />
        <group ref={rods}>
          {RODS.map(([rx, rz, r]) => (
            <mesh key={`${rx},${rz}`} position={[rx, 0, rz]} castShadow>
              <cylinderGeometry args={[r, r, 1, 16]} />
              <meshStandardMaterial color="#e1e5ea" metalness={metalness(1)} roughness={0.2} />
            </mesh>
          ))}
        </group>
        <group ref={plunger}>
          <mesh position={[0, PLATE_TOP - 0.0225, 0]} castShadow>
            <boxGeometry args={[0.3, 0.045, 0.3]} />
            <meshStandardMaterial
              ref={plateMat}
              color="#8b929a"
              metalness={metalness(0.55)}
              roughness={0.45}
            />
          </mesh>
          <Static build={buildPusher} pickable />
        </group>
      </group>
      <ContactShadow position={[0, DECK_Y + 0.012, 0]} size={[2.2, 2.2]} opacity={0.3} />
      <StatusMarker
        id="TestSocket"
        bounds={{ ...bounds, center: [0, bounds.center[1], bounds.center[2]] }}
        tag={false}
        lamp={[0.52, -0.54, 0.77]}
      />
    </group>
  )
}
