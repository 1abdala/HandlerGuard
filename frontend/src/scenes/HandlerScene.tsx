import { OrbitControls } from '@react-three/drei'
import { Canvas, useFrame, useThree } from '@react-three/fiber'
import { Suspense, useEffect } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../store/liveState'
import { motion } from '../store/motion'
import { useMachineStore } from '../store/machineStore'
import { CameraRig } from './CameraRig'
import { DEFAULT_LAYOUT, OVERVIEW_POSE } from './layout'
import { disposeAssets } from './assets'
import { Conveyors } from './parts/Conveyors'
import { Devices } from './parts/Devices'
import { GantryArm } from './parts/GantryArm'
import { InputTray } from './parts/InputTray'
import { MachineFrame } from './parts/MachineFrame'
import { SortGateAndBins } from './parts/SortGateAndBins'
import { StageAndVision } from './parts/StageAndVision'
import { TestSocket } from './parts/TestSocket'
import { sceneProbe } from './sceneProbe'
import { Studio } from './Studio'
import { renderQuality } from './quality'

/** Moves the playback on once per frame, before any part reads it (it is the first child of the canvas). */
function MotionClock() {
  useFrame((_, dt) => void motion.advance(dt))
  return null
}

let renderedScene: THREE.Scene | null = null

function FrameCounter() {
  const root = useThree((s) => s.scene)
  useEffect(() => {
    renderedScene = root
    return () => {
      renderedScene = null
    }
  }, [root])
  const camera = useThree((s) => s.camera)
  const gl = useThree((s) => s.gl)
  const controls = useThree((s) => s.controls) as {
    target: { toArray: () => [number, number, number] }
  } | null
  useFrame(() => {
    sceneProbe.frames++
    sceneProbe.drawCalls = gl.info.render.calls
    sceneProbe.triangles = gl.info.render.triangles
    sceneProbe.camera = camera.position.toArray() as [number, number, number]
    if (controls) sceneProbe.cameraTarget = controls.target.toArray()
  })
  return null
}

/** The interactive 3D digital twin. Everything it shows is derived from the simulator snapshot. */
export function HandlerScene() {
  const layout = useMachineStore((s) => s.config?.layout) ?? DEFAULT_LAYOUT
  const select = useMachineStore((s) => s.select)

  useEffect(() => {
    // Test hook: lets end-to-end tests compare what was rendered with the authoritative snapshot.
    const w = window as unknown as { __handlerGuard?: unknown }
    w.__handlerGuard = {
      snapshot: () => getLatestSnapshot(),
      scene: () => ({ ...sceneProbe }),
      root: () => renderedScene,
    }
    return () => {
      delete w.__handlerGuard
      disposeAssets()
    }
  }, [])

  return (
    <Canvas
      shadows="percentage"
      dpr={renderQuality() === 'lite' ? 0.85 : [1, 1.75]}
      camera={{ fov: 30, near: 0.1, far: 120, position: OVERVIEW_POSE.position }}
      gl={{
        antialias: renderQuality() === 'high',
        powerPreference: 'high-performance',
        toneMapping: THREE.NeutralToneMapping,
      }}
      scene={{ environmentIntensity: 0.75 }}
      onPointerMissed={() => select(null)}
      aria-label="3D view of the test handler"
    >
      <MotionClock />
      <Studio />
      <Suspense fallback={null}>
        <MachineFrame layout={layout} />
        <Conveyors />
        <InputTray layout={layout} />
        <StageAndVision layout={layout} />
        <TestSocket layout={layout} />
        <SortGateAndBins layout={layout} />
        <GantryArm layout={layout} />
        <Devices />
      </Suspense>
      <OrbitControls
        makeDefault
        enableDamping
        dampingFactor={0.12}
        minDistance={2}
        maxDistance={26}
        maxPolarAngle={Math.PI / 2.05}
        target={OVERVIEW_POSE.target}
      />
      <CameraRig />
      <FrameCounter />
    </Canvas>
  )
}
