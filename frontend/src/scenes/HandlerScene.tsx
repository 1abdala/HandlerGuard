import { Grid, OrbitControls } from '@react-three/drei'
import { Canvas, useFrame, useThree } from '@react-three/fiber'
import { Suspense, useEffect } from 'react'
import { getLatestSnapshot } from '../store/liveState'
import { useMachineStore } from '../store/machineStore'
import { CameraRig } from './CameraRig'
import { DEFAULT_LAYOUT, OVERVIEW_POSE } from './layout'
import { Devices } from './parts/Devices'
import { GantryArm } from './parts/GantryArm'
import { InputTray } from './parts/InputTray'
import { MachineFrame } from './parts/MachineFrame'
import { SortGateAndBins } from './parts/SortGateAndBins'
import { StageAndVision } from './parts/StageAndVision'
import { TestSocket } from './parts/TestSocket'
import { sceneProbe } from './sceneProbe'

function FrameCounter() {
  const camera = useThree((s) => s.camera)
  const controls = useThree((s) => s.controls) as {
    target: { toArray: () => [number, number, number] }
  } | null
  useFrame(() => {
    sceneProbe.frames++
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
    w.__handlerGuard = { snapshot: () => getLatestSnapshot(), scene: () => ({ ...sceneProbe }) }
    return () => {
      delete w.__handlerGuard
    }
  }, [])

  return (
    <Canvas
      shadows
      flat
      dpr={[1, 1.75]}
      camera={{ fov: 36, near: 0.1, far: 80, position: OVERVIEW_POSE.position }}
      gl={{ antialias: true, powerPreference: 'high-performance' }}
      onPointerMissed={() => select(null)}
      aria-label="3D view of the test handler"
    >
      <color attach="background" args={['#0a0e14']} />
      <fog attach="fog" args={['#0a0e14', 16, 36]} />
      <hemisphereLight args={['#d6e4ff', '#2a3646', 1.25]} />
      <directionalLight
        position={[5, 9, 6]}
        intensity={2.6}
        castShadow
        shadow-mapSize={[1024, 1024]}
        shadow-camera-left={-7}
        shadow-camera-right={7}
        shadow-camera-top={5}
        shadow-camera-bottom={-5}
        shadow-bias={-0.0004}
      />
      <pointLight position={[-4, 3.5, 4.5]} intensity={28} color="#8dbbff" distance={16} />
      <pointLight position={[4, 3.5, 4.5]} intensity={22} color="#ffe2b0" distance={16} />
      <Suspense fallback={null}>
        <Grid
          position={[0, -0.95, 0]}
          args={[40, 40]}
          cellSize={0.5}
          cellThickness={0.5}
          cellColor="#1a2433"
          sectionSize={2.5}
          sectionThickness={1}
          sectionColor="#27384f"
          fadeDistance={22}
          infiniteGrid
        />
        <MachineFrame layout={layout} />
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
        maxDistance={18}
        maxPolarAngle={Math.PI / 2.05}
        target={OVERVIEW_POSE.target}
      />
      <CameraRig />
      <FrameCounter />
    </Canvas>
  )
}
