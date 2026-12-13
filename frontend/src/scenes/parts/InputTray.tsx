import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import { type Layout, MM, componentBounds, toSceneX } from '../layout'
import { sceneProbe } from '../sceneProbe'
import { Box, PALETTE } from './primitives'
import { StatusMarker } from './StatusMarker'

/** Tray shuttle: the plate slides in X/Y so the next device sits under the pick position (offset comes from the simulator). */
export function InputTray({ layout }: { layout: Layout }) {
  const plate = useRef<THREE.Group>(null)
  const current = useRef({ x: 0, y: 0 })
  const focusOn = useMachineStore((s) => s.focusOn)
  const base = toSceneX(layout.trayX)

  useFrame((_, dt) => {
    const snap = getLatestSnapshot()
    if (!snap || !plate.current) return
    current.current.x = THREE.MathUtils.damp(current.current.x, snap.tray.offsetX, 24, dt)
    current.current.y = THREE.MathUtils.damp(current.current.y, snap.tray.offsetY, 24, dt)
    plate.current.position.x = base + current.current.x * MM
    plate.current.position.z = current.current.y * MM
    sceneProbe.trayOffsetXmm = current.current.x
  })

  return (
    <group onClick={(e) => (e.stopPropagation(), focusOn('InputTray'))}>
      <Box p={[base, 0.04, 0]} s={[1.9, 0.08, 1.5]} c={PALETTE.steelDark} />
      <Box p={[base, 0.085, -0.72]} s={[1.9, 0.05, 0.06]} c={PALETTE.steel} />
      <Box p={[base, 0.085, 0.72]} s={[1.9, 0.05, 0.06]} c={PALETTE.steel} />
      <group ref={plate} position={[base, 0, 0]}>
        <Box p={[0, 0.07, 0]} s={[1.3, 0.025, 1.0]} c="#7e92ab" metal={0.5} rough={0.4} />
        {Array.from({ length: layout.trayCapacity }, (_, i) => (
          <Box
            key={i}
            p={[((i % 4) - 1.5) * 0.22, 0.083, (Math.floor(i / 4) - 1) * 0.22]}
            s={[0.19, 0.004, 0.19]}
            c="#4d5c70"
            metal={0.1}
            rough={0.9}
          />
        ))}
      </group>
      <StatusMarker id="InputTray" bounds={componentBounds('InputTray', layout)} tag={false} />
    </group>
  )
}
