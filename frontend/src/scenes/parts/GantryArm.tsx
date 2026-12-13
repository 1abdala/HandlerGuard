import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import { ARM_BEAM_Y, ARM_HOUSING_BOTTOM_Y, type Layout, MM, componentBounds, toSceneX } from '../layout'
import { sceneProbe } from '../sceneProbe'
import { Box, PALETTE } from './primitives'
import { StatusMarker } from './StatusMarker'

const NOZZLE_LENGTH = 0.14

/** Gantry carriage with a Z rod and vacuum nozzle. X/Z come straight from the simulator's axis positions. */
export function GantryArm({ layout }: { layout: Layout }) {
  const carriage = useRef<THREE.Group>(null)
  const rod = useRef<THREE.Mesh>(null)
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
    nozzle.current.position.y = tipY + NOZZLE_LENGTH / 2

    // Vacuum glow: intensity follows the measured vacuum level, colour follows PickArm health.
    const hold = useMachineStore.getState().config?.baselines.vacuumHoldKpa ?? 70
    const level = snap.arm.vacuumOn ? THREE.MathUtils.clamp(snap.telemetry.vacuumKpa / hold, 0, 1) : 0
    const status = snap.components.find((c) => c.id === 'PickArm')?.status ?? 'Normal'
    if (glow.current) {
      glow.current.emissiveIntensity = snap.arm.vacuumOn ? 0.4 + 2.2 * level : 0.05
      glow.current.emissive.set(status === 'Fault' ? '#ff4d4f' : status === 'Warning' ? '#ffb020' : '#4fd1ff')
    }
    if (suction.current) {
      suction.current.visible = snap.arm.vacuumOn
      const m = suction.current.material as THREE.MeshBasicMaterial
      m.opacity = 0.1 + 0.25 * level
      m.color.set(status === 'Normal' ? '#4fd1ff' : status === 'Warning' ? '#ffb020' : '#ff4d4f')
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
      <Box p={[0, ARM_BEAM_Y - 0.2, 0]} s={[0.62, 0.24, 0.52]} c={PALETTE.steel} metal={0.7} rough={0.3} />
      <Box p={[0, ARM_BEAM_Y - 0.2, 0.28]} s={[0.4, 0.14, 0.04]} c={PALETTE.accent} metal={0.2} />
      <Box
        p={[0, ARM_HOUSING_BOTTOM_Y + 0.28, 0]}
        s={[0.34, 0.56, 0.34]}
        c={PALETTE.steelDark}
        metal={0.6}
        rough={0.4}
      />
      <mesh ref={rod} castShadow>
        <cylinderGeometry args={[0.045, 0.045, 1, 16]} />
        <meshStandardMaterial color="#c9d3df" metalness={0.9} roughness={0.2} />
      </mesh>
      <group ref={nozzle}>
        <mesh castShadow>
          <cylinderGeometry args={[0.07, 0.04, NOZZLE_LENGTH, 20]} />
          <meshStandardMaterial
            ref={glow}
            color="#2a3a4c"
            metalness={0.5}
            roughness={0.35}
            emissive="#4fd1ff"
            emissiveIntensity={0.05}
          />
        </mesh>
        <mesh ref={suction} position={[0, -NOZZLE_LENGTH / 2 - 0.02, 0]} visible={false}>
          <cylinderGeometry args={[0.025, 0.11, 0.06, 20, 1, true]} />
          <meshBasicMaterial
            color="#4fd1ff"
            transparent
            opacity={0.25}
            depthWrite={false}
            side={THREE.DoubleSide}
          />
        </mesh>
      </group>
      <StatusMarker id="PickArm" bounds={componentBounds('PickArm', layout)} />
    </group>
  )
}
