import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import type { Builder } from '../build'
import { ARM_BEAM_Y, ARM_HOUSING_BOTTOM_Y, type Layout, MM, componentBounds, toSceneX } from '../layout'
import { metalness } from '../quality'
import { sceneProbe } from '../sceneProbe'
import { Static } from './Static'
import { StatusMarker } from './StatusMarker'

const NOZZLE_LENGTH = 0.14
const GLOW = { Normal: '#22c55e', Warning: '#ffb020', Fault: '#ff3b30' } as const

/** Carriage on the X rails, Z-axis housing, motor and cabling. Everything here travels with the carriage. */
function buildCarriage(b: Builder): void {
  const y = ARM_BEAM_Y
  const hTop = y - 0.19
  const hH = hTop - ARM_HOUSING_BOTTOM_Y
  const hC = (hTop + ARM_HOUSING_BOTTOM_Y) / 2
  b.box('alu', [0, y, 0.31], [0.66, 0.46, 0.04], 0.012)
  for (const sx of [-1, 1])
    for (const dy of [-0.09, 0.09]) b.box('graphite', [sx * 0.2, y + dy, 0.275], [0.16, 0.08, 0.05], 0.012)
  b.box('alu', [0, y - 0.21, 0.07], [0.5, 0.04, 0.6], 0.01)
  b.box('graphite', [0, hC, 0], [0.34, hH, 0.34], 0.035)
  b.box('alu', [0, ARM_HOUSING_BOTTOM_Y + 0.015, 0], [0.38, 0.03, 0.38], 0.01)
  // Z motor (vertical) on the carriage plate, with flange and connector
  b.cyl('graphite', [0, y + 0.35, 0.31], 0.085, 0.24, 'y', 20)
  b.cyl('aluDark', [0, y + 0.225, 0.31], 0.1, 0.03, 'y', 20)
  b.box('black', [0.1, y + 0.4, 0.31], [0.07, 0.06, 0.06], 0.01)
  b.tube(
    'black',
    [
      [0.11, y + 0.4, 0.31],
      [0.2, y + 0.42, 0.24],
      [0.22, y + 0.33, 0.0],
      [0.2, y + 0.28, -0.12],
    ],
    0.012,
    16,
  )
  // pneumatic port block and fitting on the housing
  b.box('black', [0, hC + 0.1, 0.185], [0.12, 0.1, 0.03], 0.008)
  b.cyl('brass', [0.05, hC + 0.1, 0.21], 0.016, 0.03, 'z', 10)
}

/** Gantry carriage with a Z rod and vacuum nozzle. X/Z come straight from the simulator's axis positions. */
export function GantryArm({ layout }: { layout: Layout }) {
  const carriage = useRef<THREE.Group>(null)
  const rod = useRef<THREE.Mesh>(null)
  const line = useRef<THREE.Mesh>(null)
  const nozzle = useRef<THREE.Group>(null)
  const glow = useRef<THREE.MeshStandardMaterial>(null)
  const suction = useRef<THREE.Mesh>(null)
  const pose = useRef({ x: layout.trayX, z: 0 })
  const focusOn = useMachineStore((s) => s.focusOn)

  useFrame((_, dt) => {
    const snap = getLatestSnapshot()
    if (!snap || !carriage.current || !rod.current || !nozzle.current) return
    pose.current.x = THREE.MathUtils.damp(pose.current.x, snap.arm.x, 26, dt)
    pose.current.z = THREE.MathUtils.damp(pose.current.z, snap.arm.z, 26, dt)

    carriage.current.position.x = toSceneX(pose.current.x)
    const tipY = (layout.gripperTopHeight - pose.current.z) * MM
    const rodTop = ARM_HOUSING_BOTTOM_Y
    const rodLen = Math.max(0.05, rodTop - (tipY + NOZZLE_LENGTH))
    rod.current.scale.y = rodLen
    rod.current.position.y = rodTop - rodLen / 2
    if (line.current) {
      line.current.scale.y = rodLen
      line.current.position.y = rodTop - rodLen / 2
    }
    nozzle.current.position.y = tipY + NOZZLE_LENGTH / 2

    // Vacuum indicator: brightness follows the measured vacuum level, colour follows PickArm health.
    const hold = useMachineStore.getState().config?.baselines.vacuumHoldKpa ?? 70
    const level = snap.arm.vacuumOn ? THREE.MathUtils.clamp(snap.telemetry.vacuumKpa / hold, 0, 1) : 0
    const status = snap.components.find((c) => c.id === 'PickArm')?.status ?? 'Normal'
    if (glow.current) {
      glow.current.emissiveIntensity = snap.arm.vacuumOn ? 0.5 + 2.0 * level : 0.05
      glow.current.emissive.set(GLOW[status])
    }
    if (suction.current) {
      suction.current.visible = snap.arm.vacuumOn
      const m = suction.current.material as THREE.MeshBasicMaterial
      m.opacity = 0.08 + 0.2 * level
      m.color.set(GLOW[status])
    }

    sceneProbe.armXmm = pose.current.x
    sceneProbe.armZmm = pose.current.z
    sceneProbe.tipY = tipY
    sceneProbe.vacuumGlow = snap.arm.vacuumOn ? level : 0
  })

  return (
    <group
      ref={carriage}
      position={[toSceneX(layout.trayX), 0, 0]}
      onClick={(e) => (e.stopPropagation(), focusOn('PickArm'))}
    >
      <Static build={buildCarriage} pickable />
      <mesh ref={rod} castShadow>
        <cylinderGeometry args={[0.04, 0.04, 1, 20]} />
        <meshStandardMaterial color="#e1e5ea" metalness={metalness(1)} roughness={0.18} />
      </mesh>
      <mesh ref={line} position={[0.085, 0.7, 0]} castShadow>
        <cylinderGeometry args={[0.012, 0.012, 1, 10]} />
        <meshStandardMaterial color="#1b1d20" roughness={0.8} />
      </mesh>
      <group ref={nozzle}>
        <mesh position={[0, 0.04, 0]} castShadow>
          <cylinderGeometry args={[0.06, 0.06, 0.06, 24]} />
          <meshStandardMaterial color="#c3c8ce" metalness={metalness(0.95)} roughness={0.35} />
        </mesh>
        <mesh position={[0, 0.003, 0]}>
          <cylinderGeometry args={[0.066, 0.066, 0.012, 24]} />
          <meshStandardMaterial
            ref={glow}
            color="#2a2d31"
            roughness={0.4}
            emissive="#22c55e"
            emissiveIntensity={0.05}
          />
        </mesh>
        <mesh position={[0, -0.04, 0]} castShadow>
          <cylinderGeometry args={[0.04, 0.08, 0.06, 24]} />
          <meshStandardMaterial color="#1c1e21" roughness={0.9} />
        </mesh>
        <mesh ref={suction} position={[0, -NOZZLE_LENGTH / 2 - 0.02, 0]} visible={false}>
          <cylinderGeometry args={[0.03, 0.12, 0.06, 20, 1, true]} />
          <meshBasicMaterial
            color="#22c55e"
            transparent
            opacity={0.2}
            depthWrite={false}
            side={THREE.DoubleSide}
          />
        </mesh>
      </group>
      <StatusMarker id="PickArm" bounds={componentBounds('PickArm', layout)} lamp={[0.22, 0.7, 0.27]} />
    </group>
  )
}
