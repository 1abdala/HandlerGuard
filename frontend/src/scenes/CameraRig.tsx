import { useFrame, useThree } from '@react-three/fiber'
import { useEffect, useRef } from 'react'
import * as THREE from 'three'
import type { OrbitControls as OrbitControlsImpl } from 'three-stdlib'
import { getLatestSnapshot } from '../store/liveState'
import { useMachineStore } from '../store/machineStore'
import { DEFAULT_LAYOUT, cameraPoseFor } from './layout'

/** Smoothly flies the camera to the requested component; any manual orbit/zoom cancels the fly-to. */
export function CameraRig() {
  const camera = useThree((s) => s.camera)
  const controls = useThree((s) => s.controls) as OrbitControlsImpl | null
  const focus = useMachineStore((s) => s.focus)
  const goal = useRef<{ position: THREE.Vector3; target: THREE.Vector3 } | null>(null)

  useEffect(() => {
    if (focus.token === 0) return
    const layout = useMachineStore.getState().config?.layout ?? DEFAULT_LAYOUT
    const armX = getLatestSnapshot()?.arm.x ?? 0
    const pose = cameraPoseFor(focus.target, layout, armX)
    goal.current = {
      position: new THREE.Vector3(...pose.position),
      target: new THREE.Vector3(...pose.target),
    }
  }, [focus])

  useEffect(() => {
    if (!controls) return
    const cancel = () => {
      goal.current = null
    }
    controls.addEventListener('start', cancel)
    return () => controls.removeEventListener('start', cancel)
  }, [controls])

  useFrame((_, dt) => {
    const g = goal.current
    if (!g || !controls) return
    const k = 1 - Math.exp(-dt * 4.5)
    camera.position.lerp(g.position, k)
    controls.target.lerp(g.target, k)
    controls.update()
    if (camera.position.distanceTo(g.position) < 0.02 && controls.target.distanceTo(g.target) < 0.02)
      goal.current = null
  })

  return null
}
