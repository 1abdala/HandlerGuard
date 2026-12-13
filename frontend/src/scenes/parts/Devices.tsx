import { useFrame } from '@react-three/fiber'
import { useEffect, useMemo, useRef } from 'react'
import * as THREE from 'three'
import { RoundedBoxGeometry } from 'three/examples/jsm/geometries/RoundedBoxGeometry.js'
import { mergeGeometries } from 'three/examples/jsm/utils/BufferGeometryUtils.js'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import type { DeviceSnapshot } from '../../types/machine'
import { DEVICE_COLOR, toSceneX, toSceneY, toSceneZ } from '../layout'
import { metalness } from '../quality'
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

/** Geometry shared by every device: a moulded QFP-style package with gull-wing leads and a status marking. */
function useDeviceGeometry() {
  const geo = useMemo(() => {
    const body = new RoundedBoxGeometry(0.15, 0.03, 0.15, 2, 0.008)
    body.translate(0, 0, 0)
    const leads: THREE.BufferGeometry[] = []
    for (let i = 0; i < 8; i++) {
      const o = -0.0675 + i * 0.0193
      for (const [x, z, rx, rz] of [
        [o, 0.087, 0.026, 0.03],
        [o, -0.087, 0.026, 0.03],
        [0.087, o, 0.03, 0.026],
        [-0.087, o, 0.03, 0.026],
      ] as const) {
        const g = new THREE.BoxGeometry(rx, 0.004, rz)
        g.translate(x, -0.006, z)
        leads.push(g.toNonIndexed())
      }
    }
    const leadGeo = mergeGeometries(leads, false)
    leads.forEach((g) => g.dispose())
    const label = new THREE.BoxGeometry(0.11, 0.003, 0.11)
    label.translate(0, 0.0165, 0)
    const pin1 = new THREE.CylinderGeometry(0.008, 0.008, 0.002, 12)
    pin1.translate(-0.055, 0.0182, -0.055)
    return { body, leadGeo, label, pin1 }
  }, [])
  useEffect(
    () => () => {
      geo.body.dispose()
      geo.leadGeo?.dispose()
      geo.label.dispose()
      geo.pin1.dispose()
    },
    [geo],
  )
  return geo
}

type Geo = ReturnType<typeof useDeviceGeometry>

function DeviceMesh({ id, geo }: { id: string; geo: Geo }) {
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
      mat.current.emissive.set(held ? '#ff3b30' : d.status === 'Testing' ? '#ffb020' : '#000000')
      mat.current.emissiveIntensity = held
        ? 0.5 + 0.5 * Math.sin(clock.elapsedTime * 8)
        : d.status === 'Testing'
          ? 0.45
          : 0
    }
  })

  return (
    <group ref={group} visible={false}>
      <mesh geometry={geo.body} castShadow>
        <meshStandardMaterial color="#17191c" metalness={0.15} roughness={0.55} />
      </mesh>
      {geo.leadGeo && (
        <mesh geometry={geo.leadGeo} castShadow>
          <meshStandardMaterial color="#cfd4d9" metalness={metalness(1)} roughness={0.28} />
        </mesh>
      )}
      <mesh geometry={geo.label}>
        <meshStandardMaterial ref={mat} color="#8fa3bd" metalness={0.1} roughness={0.5} />
      </mesh>
      <mesh geometry={geo.pin1}>
        <meshStandardMaterial color="#f2f4f6" roughness={0.6} />
      </mesh>
    </group>
  )
}

/** One mesh per device id in the authoritative snapshot; positions are read from the live snapshot each frame. */
export function Devices() {
  const ids = useMachineStore((s) => s.view?.devices.map((d) => d.id).join(',') ?? '')
  const geo = useDeviceGeometry()
  useFrame(() => {
    sceneProbe.deviceMeshes = ids === '' ? 0 : ids.split(',').length
  })
  if (!ids) return null
  return (
    <>
      {ids.split(',').map((id) => (
        <DeviceMesh key={id} id={id} geo={geo} />
      ))}
    </>
  )
}
