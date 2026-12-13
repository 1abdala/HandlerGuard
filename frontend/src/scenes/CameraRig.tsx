import { useFrame, useThree } from '@react-three/fiber'
import { useEffect, useRef } from 'react'
import * as THREE from 'three'
import type { OrbitControls as OrbitControlsImpl } from 'three-stdlib'
import { getLatestSnapshot } from '../store/liveState'
import { useMachineStore } from '../store/machineStore'
import { DEFAULT_LAYOUT, cameraPoseFor, fitOverview } from './layout'

/**
 * Smoothly flies the camera to the requested component; any manual orbit/zoom cancels the fly-to.
 * Until the user touches the camera, the overview is re-fitted whenever the viewport changes shape, so the whole machine
 * is always framed the way the demo expects, on a wide monitor or a narrow window alike.
 */
export function CameraRig() {
  const camera = useThree((s) => s.camera)
  const controls = useThree((s) => s.controls) as OrbitControlsImpl | null
  const size = useThree((s) => s.size)
  const focus = useMachineStore((s) => s.focus)
  const goal = useRef<{ position: THREE.Vector3; target: THREE.Vector3 } | null>(null)
  const autoFit = useRef(true)
  const aspect = size.width / Math.max(1, size.height)
  const aspectRef = useRef(aspect)

  useEffect(() => {
    aspectRef.current = aspect
  }, [aspect])

  useEffect(() => {
    if (focus.token === 0) return
    const layout = useMachineStore.getState().config?.layout ?? DEFAULT_LAYOUT
    const armX = getLatestSnapshot()?.arm.x ?? 0
    const pose = cameraPoseFor(focus.target, layout, armX, aspectRef.current)
    autoFit.current = focus.target === 'Overview'
    goal.current = {
      position: new THREE.Vector3(...pose.position),
      target: new THREE.Vector3(...pose.target),
    }
  }, [focus])

  // Keep the untouched overview framed when the viewport changes shape.
  useEffect(() => {
    if (!controls || !autoFit.current || goal.current) return
    const pose = fitOverview(aspect)
    camera.position.set(...pose.position)
    controls.target.set(...pose.target)
    controls.update()
  }, [aspect, camera, controls])

  useEffect(() => {
    if (!controls) return
    const cancel = () => {
      goal.current = null
      autoFit.current = false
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
