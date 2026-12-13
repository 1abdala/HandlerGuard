import { Html } from '@react-three/drei'
import { useFrame } from '@react-three/fiber'
import { useMemo, useRef } from 'react'
import * as THREE from 'three'
import { useMachineStore } from '../../store/machineStore'
import type { ComponentId } from '../../types/machine'
import { COMPONENT_LABEL, STATUS_COLOR, type Bounds } from '../layout'

interface Props {
  id: ComponentId
  bounds: Bounds
  /** Show the floating tag for warnings and faults. */
  tag?: boolean
}

/**
 * Consistent status language for every component: a green/amber/red LED, a pulsing coloured volume for
 * warnings and faults, a floating tag naming the alarm, and a blue outline when selected.
 */
export function StatusMarker({ id, bounds, tag = true }: Props) {
  const status = useMachineStore((s) => s.view?.components.find((c) => c.id === id)?.status ?? 'Normal')
  const detail = useMachineStore((s) => s.view?.components.find((c) => c.id === id)?.detail ?? null)
  const alarmCode = useMachineStore(
    (s) =>
      s.view?.activeAlarms
        .filter((a) => a.component === id)
        .sort((a, b) => (a.severity === b.severity ? 0 : a.severity === 'Fault' ? -1 : 1))[0]?.code ?? null,
  )
  const selected = useMachineStore((s) => s.selected === id)

  const { center, size } = bounds
  const edges = useMemo(() => new THREE.EdgesGeometry(new THREE.BoxGeometry(...size)), [size])
  const selEdges = useMemo(
    () => new THREE.EdgesGeometry(new THREE.BoxGeometry(size[0] + 0.08, size[1] + 0.08, size[2] + 0.08)),
    [size],
  )
  const fill = useRef<THREE.MeshBasicMaterial>(null)
  const line = useRef<THREE.LineBasicMaterial>(null)

  useFrame(({ clock }) => {
    if (status === 'Normal') return
    const rate = status === 'Fault' ? 5 : 2.2
    const pulse = 0.5 + 0.5 * Math.sin(clock.elapsedTime * rate)
    if (fill.current) fill.current.opacity = status === 'Fault' ? 0.1 + 0.2 * pulse : 0.06 + 0.07 * pulse
    if (line.current) line.current.opacity = 0.6 + 0.4 * pulse
  })

  const color = STATUS_COLOR[status]
  return (
    <group position={center} userData={{ componentId: id, status }}>
      {status !== 'Normal' && (
        <>
          <mesh renderOrder={5}>
            <boxGeometry args={size} />
            <meshBasicMaterial ref={fill} color={color} transparent opacity={0.15} depthWrite={false} />
          </mesh>
          <lineSegments geometry={edges} renderOrder={6}>
            <lineBasicMaterial ref={line} color={color} transparent />
          </lineSegments>
        </>
      )}
      {selected && (
        <lineSegments geometry={selEdges} renderOrder={7}>
          <lineBasicMaterial color="#3aa3ff" />
        </lineSegments>
      )}
      {/* Status LED, always visible. */}
      <mesh position={[-size[0] / 2 + 0.06, size[1] / 2 + 0.07, size[2] / 2 - 0.06]}>
        <sphereGeometry args={[0.055, 16, 12]} />
        <meshStandardMaterial
          color={color}
          emissive={color}
          emissiveIntensity={status === 'Normal' ? 0.6 : 1.8}
        />
      </mesh>
      {tag && status !== 'Normal' && (
        <Html
          position={[0, size[1] / 2 + 0.38, 0]}
          center
          distanceFactor={9}
          zIndexRange={[20, 0]}
          style={{ pointerEvents: 'none' }}
        >
          <div className={`scene-tag scene-tag-${status.toLowerCase()}`} title={detail ?? undefined}>
            <b>{status === 'Fault' ? 'FAULT' : 'WARNING'}</b> · {COMPONENT_LABEL[id]}
            {alarmCode && <span className="scene-tag-code">{alarmCode}</span>}
          </div>
        </Html>
      )}
    </group>
  )
}
