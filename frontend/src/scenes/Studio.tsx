import { useThree } from '@react-three/fiber'
import { useEffect, useMemo } from 'react'
import * as THREE from 'three'
import { RoomEnvironment } from 'three/examples/jsm/environments/RoomEnvironment.js'
import { getAssets } from './assets'
import { FLOOR_Y } from './layout'
import { renderQuality } from './quality'

export const BACKDROP = '#dde1e5'

/** Soft dark disc/rectangle that fakes ambient occlusion where an object meets the floor or deck. */
export function ContactShadow({
  position,
  size,
  opacity = 0.35,
}: {
  position: [number, number, number]
  size: [number, number]
  opacity?: number
}) {
  const blob = getAssets().blob
  return (
    <mesh position={position} rotation={[-Math.PI / 2, 0, 0]} renderOrder={1} raycast={() => null}>
      <planeGeometry args={size} />
      <meshBasicMaterial
        map={blob}
        color="#000000"
        transparent
        opacity={opacity}
        depthWrite={false}
        polygonOffset
        polygonOffsetFactor={-2}
      />
    </mesh>
  )
}

/** Neutral light-grey factory floor, soft image-based lighting, a key light with shadows and a gentle fill. */
export function Studio() {
  const gl = useThree((s) => s.gl)
  const floor = getAssets().floor
  const lite = renderQuality() === 'lite'

  // Procedural "room" light probe: gives the metals something to reflect without downloading an HDRI.
  const probe = useMemo(() => {
    if (lite) return null
    const pmrem = new THREE.PMREMGenerator(gl)
    const room = new RoomEnvironment()
    const target = pmrem.fromScene(room, 0.04)
    room.dispose()
    pmrem.dispose()
    return target
  }, [gl, lite])
  useEffect(() => () => probe?.dispose(), [probe])

  return (
    <>
      <color attach="background" args={[BACKDROP]} />
      {probe && <primitive object={probe.texture} attach="environment" />}
      <fog attach="fog" args={[BACKDROP, 26, 64]} />
      <hemisphereLight args={['#ffffff', '#9ca3ab', lite ? 1.5 : 0.65]} />
      <directionalLight
        position={[7, 13, 9]}
        intensity={2.4}
        castShadow={!lite}
        shadow-mapSize={[2048, 2048]}
        shadow-camera-left={-9}
        shadow-camera-right={9}
        shadow-camera-top={8}
        shadow-camera-bottom={-8}
        shadow-camera-near={2}
        shadow-camera-far={40}
        shadow-bias={-0.0003}
        shadow-normalBias={0.03}
      />
      {!lite && <directionalLight position={[-9, 6, 5]} intensity={0.55} color="#e6eefc" />}
      <mesh position={[0, FLOOR_Y, 0]} rotation={[-Math.PI / 2, 0, 0]} receiveShadow raycast={() => null}>
        <planeGeometry args={[84, 84]} />
        <meshLambertMaterial map={floor} />
      </mesh>
      <ContactShadow position={[0, FLOOR_Y + 0.004, 0]} size={[15.5, 7.6]} opacity={0.5} />
    </>
  )
}
