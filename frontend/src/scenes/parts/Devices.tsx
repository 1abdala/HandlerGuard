import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import type { DeviceSnapshot } from '../../types/machine'
import { DEVICE_COLOR, toSceneX, toSceneY, toSceneZ } from '../layout'
import { sceneProbe } from '../sceneProbe'

const deviceMaps = new WeakMap<object, Map<string, DeviceSnapshot>>()

function deviceMap(snapshot: { devices: DeviceSnapshot[] }): Map<string, DeviceSnapshot> {
  let map = deviceMaps.get(snapshot)
  if (!map) {
    map = new Map(snapshot.devices.map((d) => [d.id, d]))
    deviceMaps.set(snapshot, map)
  }
  return map
}

function DeviceMesh({ id }: { id: string }) {
  const group = useRef<THREE.Group>(null)
  const mat = useRef<THREE.MeshStandardMaterial>(null)
  const initialised = useRef(false)

  useFrame(({ clock }, dt) => {
    const snap = getLatestSnapshot()
    const g = group.current
    if (!snap || !g) return
    const d = deviceMap(snap).get(id)
    g.visible = d !== undefined && d.status !== 'Purged'
    if (!d) return
    const tx = toSceneX(d.x)
    const ty = toSceneY(d.z)
    const tz = toSceneZ(d.y)
    if (!initialised.current) {
      g.position.set(tx, ty, tz)
      initialised.current = true
    } else {
      g.position.x = THREE.MathUtils.damp(g.position.x, tx, 26, dt)
      g.position.y = THREE.MathUtils.damp(g.position.y, ty, 26, dt)
      g.position.z = THREE.MathUtils.damp(g.position.z, tz, 26, dt)
    }
    if (mat.current) {
      mat.current.color.set(DEVICE_COLOR[d.status])
      const held = d.status === 'Held'
      mat.current.emissive.set(held ? '#ff4d4f' : d.status === 'Testing' ? '#ffb020' : '#000000')
      mat.current.emissiveIntensity = held
        ? 0.5 + 0.5 * Math.sin(clock.elapsedTime * 8)
        : d.status === 'Testing'
          ? 0.5
          : 0
    }
  })

  return (
    <group ref={group} visible={false}>
      <mesh castShadow>
        <boxGeometry args={[0.19, 0.035, 0.19]} />
        <meshStandardMaterial ref={mat} color="#8fa3bd" metalness={0.2} roughness={0.55} />
      </mesh>
      <mesh position={[0, 0.018, 0]}>
        <boxGeometry args={[0.11, 0.008, 0.11]} />
        <meshStandardMaterial color="#10161e" metalness={0.1} roughness={0.8} />
      </mesh>
    </group>
  )
}

/** One mesh per device id in the authoritative snapshot; positions are read from the live snapshot each frame. */
export function Devices() {
  const ids = useMachineStore((s) => s.view?.devices.map((d) => d.id).join(',') ?? '')
  useFrame(() => {
    sceneProbe.deviceMeshes = ids === '' ? 0 : ids.split(',').length
  })
  if (!ids) return null
  return (
    <>
      {ids.split(',').map((id) => (
        <DeviceMesh key={id} id={id} />
      ))}
    </>
  )
}
