import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import { type Layout, componentBounds, toSceneX } from '../layout'
import { sceneProbe } from '../sceneProbe'
import { Box, Cyl, PALETTE } from './primitives'
import { StatusMarker } from './StatusMarker'

/** Positioning stage with alignment fixture, plus the vision camera that inspects the device on it. */
export function StageAndVision({ layout }: { layout: Layout }) {
  const x = toSceneX(layout.stageX)
  const plate = useRef<THREE.Group>(null)
  const beam = useRef<THREE.Mesh>(null)
  const lens = useRef<THREE.MeshStandardMaterial>(null)
  const focusOn = useMachineStore((s) => s.focusOn)

  useFrame(({ clock }) => {
    const snap = getLatestSnapshot()
    if (!snap) return
    const inspecting = snap.stepId === 'AlignInspect' && snap.state === 'Moving'
    // The alignment plate jitters in proportion to the *measured* positioning error (exaggerated for visibility).
    if (plate.current) {
      const err = snap.telemetry.positioningErrorUm * 0.0018
      plate.current.position.x = Math.sin(clock.elapsedTime * 9) * err * (inspecting ? 1 : 0.35)
      plate.current.position.z = Math.cos(clock.elapsedTime * 7) * err * (inspecting ? 1 : 0.35)
    }
    if (beam.current) {
      beam.current.visible = inspecting || snap.stepId === 'Recovery'
      const m = beam.current.material as THREE.MeshBasicMaterial
      const visionStatus = snap.components.find((c) => c.id === 'VisionCamera')?.status ?? 'Normal'
      m.color.set(visionStatus === 'Fault' ? '#ff4d4f' : visionStatus === 'Warning' ? '#ffb020' : '#7be0ff')
      m.opacity = 0.14 + 0.1 * Math.sin(clock.elapsedTime * 12)
    }
    if (lens.current) {
      const visionStatus = snap.components.find((c) => c.id === 'VisionCamera')?.status ?? 'Normal'
      lens.current.emissive.set(
        visionStatus === 'Fault' ? '#ff4d4f' : visionStatus === 'Warning' ? '#ffb020' : '#7be0ff',
      )
      lens.current.emissiveIntensity = inspecting ? 2 : 0.3
    }
    sceneProbe.inspectBeam = inspecting
  })

  return (
    <group>
      <group onClick={(e) => (e.stopPropagation(), focusOn('PositioningStage'))}>
        <Box p={[x, 0.04, 0]} s={[1.0, 0.08, 1.0]} c={PALETTE.steelDark} />
        <group ref={plate} position={[0, 0, 0]}>
          <Box p={[x, 0.073, 0]} s={[0.6, 0.025, 0.6]} c="#8aa0b8" metal={0.6} rough={0.3} />
          {[-1, 1].flatMap((sx) =>
            [-1, 1].map((sz) => (
              <Box
                key={`${sx}${sz}`}
                p={[x + sx * 0.25, 0.1, sz * 0.25]}
                s={[0.07, 0.04, 0.07]}
                c={PALETTE.accent}
              />
            )),
          )}
        </group>
        <StatusMarker id="PositioningStage" bounds={componentBounds('PositioningStage', layout)} />
      </group>
      <group onClick={(e) => (e.stopPropagation(), focusOn('VisionCamera'))}>
        <Cyl p={[x, 0.7, -1.2]} r={0.05} h={1.4} c={PALETTE.steel} />
        <Box p={[x, 1.35, -1.0]} s={[0.1, 0.1, 0.5]} c={PALETTE.steel} />
        <Box p={[x, 1.2, -0.62]} s={[0.36, 0.3, 0.3]} c="#22303f" metal={0.5} rough={0.4} />
        <mesh position={[x, 1.02, -0.62]} rotation={[0, 0, 0]}>
          <cylinderGeometry args={[0.1, 0.12, 0.12, 24]} />
          <meshStandardMaterial
            ref={lens}
            color="#0a0e13"
            metalness={0.8}
            roughness={0.15}
            emissive="#7be0ff"
            emissiveIntensity={0.3}
          />
        </mesh>
        {/* Inspection light cone from the lens to the stage. */}
        <mesh
          ref={beam}
          position={[x, 0.55, -0.31]}
          rotation={[-Math.atan2(0.62, 0.92), 0, 0]}
          visible={false}
        >
          <coneGeometry args={[0.32, 1.1, 24, 1, true]} />
          <meshBasicMaterial
            color="#7be0ff"
            transparent
            opacity={0.18}
            depthWrite={false}
            side={THREE.DoubleSide}
          />
        </mesh>
        <StatusMarker id="VisionCamera" bounds={componentBounds('VisionCamera', layout)} />
      </group>
    </group>
  )
}
