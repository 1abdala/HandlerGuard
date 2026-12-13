import { Html } from '@react-three/drei'
import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import { type Layout, componentBounds, toSceneX, toSceneZ } from '../layout'
import { sceneProbe } from '../sceneProbe'
import { Box, PALETTE } from './primitives'
import { StatusMarker } from './StatusMarker'

const GATE_TILT = 0.42

function Bin({
  id,
  x,
  z,
  color,
  label,
}: {
  id: 'PassBin' | 'FailBin'
  x: number
  z: number
  color: string
  label: string
}) {
  const focusOn = useMachineStore((s) => s.focusOn)
  const layoutBounds = componentBounds(id, {
    trayX: 0,
    stageX: 240,
    socketX: 480,
    gateX: 680,
    binOffsetY: 65,
    pickZ: 78,
    placeZ: 78,
    gripperTopHeight: 90,
    trayCapacity: 12,
  })
  return (
    <group onClick={(e) => (e.stopPropagation(), focusOn(id))}>
      <Box p={[x, 0.015, z]} s={[0.66, 0.03, 0.66]} c="#161d27" />
      <Box p={[x, 0.08, z - 0.33]} s={[0.66, 0.14, 0.03]} c={PALETTE.steelDark} />
      <Box p={[x, 0.08, z + 0.33]} s={[0.66, 0.14, 0.03]} c={PALETTE.steelDark} />
      <Box p={[x - 0.33, 0.08, z]} s={[0.03, 0.14, 0.66]} c={PALETTE.steelDark} />
      <Box p={[x + 0.33, 0.08, z]} s={[0.03, 0.14, 0.66]} c={PALETTE.steelDark} />
      <Box p={[x, 0.155, z - 0.33]} s={[0.68, 0.02, 0.04]} c={color} emissive={color} ei={0.35} />
      <Box p={[x, 0.155, z + 0.33]} s={[0.68, 0.02, 0.04]} c={color} emissive={color} ei={0.35} />
      <Html position={[x + 0.62, 0.12, z]} center distanceFactor={11} style={{ pointerEvents: 'none' }}>
        <div className="scene-label">{label}</div>
      </Html>
      <StatusMarker id={id} bounds={{ ...layoutBounds, center: [x, 0.1, z] }} tag={false} />
    </group>
  )
}

/** Tilting sort gate and the two output bins. Gate angle is driven by the simulator's sort decision. */
export function SortGateAndBins({ layout }: { layout: Layout }) {
  const x = toSceneX(layout.gateX)
  const tilt = useRef<THREE.Group>(null)
  const angle = useRef(0)
  const focusOn = useMachineStore((s) => s.focusOn)

  useFrame((_, dt) => {
    const snap = getLatestSnapshot()
    if (!snap || !tilt.current) return
    const target = snap.sortGate === 'Pass' ? GATE_TILT : snap.sortGate === 'Fail' ? -GATE_TILT : 0
    angle.current = THREE.MathUtils.damp(angle.current, target, 9, dt)
    tilt.current.rotation.x = angle.current
    sceneProbe.gateAngle = angle.current
  })

  const z = toSceneZ(layout.binOffsetY)
  return (
    <group>
      <group onClick={(e) => (e.stopPropagation(), focusOn('SortGate'))}>
        <Box p={[x, 0.07, 0]} s={[0.7, 0.14, 0.3]} c={PALETTE.steelDark} />
        <group ref={tilt} position={[x, 0.17, 0]}>
          <Box p={[0, 0, 0]} s={[0.5, 0.03, 0.62]} c="#9fb1c6" metal={0.7} rough={0.3} />
          <Box p={[-0.26, 0.04, 0]} s={[0.02, 0.07, 0.62]} c={PALETTE.accent} />
          <Box p={[0.26, 0.04, 0]} s={[0.02, 0.07, 0.62]} c={PALETTE.accent} />
        </group>
        <StatusMarker id="SortGate" bounds={componentBounds('SortGate', layout)} tag={false} />
      </group>
      <Bin id="PassBin" x={x} z={z} color="#2fd27a" label="PASS" />
      <Bin id="FailBin" x={x} z={-z} color="#ff4d4f" label="FAIL" />
    </group>
  )
}
