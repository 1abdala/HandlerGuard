import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import { type Layout, componentBounds, toSceneX } from '../layout'
import { sceneProbe } from '../sceneProbe'
import { Box, PALETTE } from './primitives'
import { StatusMarker } from './StatusMarker'

const LID_OPEN = 1.3

/** Test socket with a hinged lid. The lid angle and glow are driven by the simulator's lid/test state. */
export function TestSocket({ layout }: { layout: Layout }) {
  const x = toSceneX(layout.socketX)
  const hinge = useRef<THREE.Group>(null)
  const lidMat = useRef<THREE.MeshStandardMaterial>(null)
  const led = useRef<THREE.MeshStandardMaterial>(null)
  const angle = useRef(LID_OPEN)
  const focusOn = useMachineStore((s) => s.focusOn)

  useFrame(({ clock }, dt) => {
    const snap = getLatestSnapshot()
    if (!snap || !hinge.current) return
    angle.current = THREE.MathUtils.damp(angle.current, snap.socketLidClosed ? 0 : LID_OPEN, 10, dt)
    hinge.current.rotation.x = -angle.current
    sceneProbe.lidAngle = angle.current

    const test = snap.telemetry.testStatus
    const pulse = 0.5 + 0.5 * Math.sin(clock.elapsedTime * 8)
    if (lidMat.current) {
      lidMat.current.emissive.set(
        test === 'InProgress'
          ? '#ffb020'
          : test === 'Pass'
            ? '#2fd27a'
            : test === 'Fail'
              ? '#ff4d4f'
              : '#000000',
      )
      lidMat.current.emissiveIntensity = test === 'InProgress' ? 0.3 + 0.9 * pulse : test === 'None' ? 0 : 0.5
    }
    if (led.current) {
      led.current.emissive.set(
        test === 'InProgress'
          ? '#ffb020'
          : test === 'Pass'
            ? '#2fd27a'
            : test === 'Fail'
              ? '#ff4d4f'
              : '#3a4a5e',
      )
      led.current.emissiveIntensity = test === 'None' ? 0.2 : 1.6
    }
  })

  return (
    <group onClick={(e) => (e.stopPropagation(), focusOn('TestSocket'))}>
      <Box p={[x, 0.035, 0]} s={[1.05, 0.07, 1.05]} c={PALETTE.steelDark} />
      <Box p={[x, 0.078, 0]} s={[0.62, 0.016, 0.62]} c="#10161e" metal={0.2} rough={0.7} />
      {Array.from({ length: 16 }, (_, i) => (
        <Box
          key={i}
          p={[x + ((i % 4) - 1.5) * 0.12, 0.09, (Math.floor(i / 4) - 1.5) * 0.12]}
          s={[0.025, 0.012, 0.025]}
          c="#d9b46a"
          metal={0.9}
          rough={0.25}
        />
      ))}
      <Box p={[x + 0.5, 0.1, 0.42]} s={[0.08, 0.06, 0.08]} c="#1a222c" />
      <mesh position={[x + 0.5, 0.15, 0.42]}>
        <sphereGeometry args={[0.035, 12, 10]} />
        <meshStandardMaterial ref={led} color="#222" emissive="#3a4a5e" emissiveIntensity={0.2} />
      </mesh>
      {/* Lid hinges about the rear edge (z = -0.46). */}
      <group ref={hinge} position={[x, 0.13, -0.46]} rotation={[-LID_OPEN, 0, 0]}>
        <mesh position={[0, 0.0, 0.46]} castShadow>
          <boxGeometry args={[0.8, 0.09, 0.9]} />
          <meshStandardMaterial ref={lidMat} color="#3c5068" metalness={0.6} roughness={0.35} />
        </mesh>
        {Array.from({ length: 6 }, (_, i) => (
          <Box
            key={i}
            p={[(i - 2.5) * 0.12, 0.09, 0.46]}
            s={[0.04, 0.09, 0.8]}
            c="#7c91a8"
            metal={0.8}
            rough={0.3}
          />
        ))}
      </group>
      <StatusMarker id="TestSocket" bounds={componentBounds('TestSocket', layout)} tag={false} />
    </group>
  )
}
