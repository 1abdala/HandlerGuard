import { Html } from '@react-three/drei'
import { useFrame } from '@react-three/fiber'
import { useMemo, useRef } from 'react'
import * as THREE from 'three'
import { useMachineStore } from '../../store/machineStore'
import type { ComponentId } from '../../types/machine'
import { COMPONENT_LABEL, STATUS_COLOR, type Bounds } from '../layout'

type V3 = [number, number, number]

interface Props {
  id: ComponentId
  bounds: Bounds
  /** Show the alarm tag for warnings and faults. */
  tag?: boolean
  /** Position of the mounted indicator lamp relative to the bounds centre (facing the operator, +z). */
  lamp?: V3
}

/**
 * Status language for every component, driven by the simulator's component status:
 *  - a small indicator lamp mounted on the hardware (green / amber / red),
 *  - for warnings and faults a pulsing outline around the affected assembly and an alarm tag with the alarm code,
 *  - a blue outline while the component is selected.
 */
export function StatusMarker({ id, bounds, tag = true, lamp }: Props) {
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
  // Highlights live on the deck as a soft footprint under the assembly (like a floor marking), not as a wireframe box
  // around it: a box reads as a debugging aid, a footprint reads as part of the machine.
  const base = -size[1] / 2 + 0.012
  const outline = useMemo(() => {
    const g = new THREE.PlaneGeometry(size[0], size[2])
    const e = new THREE.EdgesGeometry(g)
    g.dispose()
    return e
  }, [size])
  const fill = useRef<THREE.MeshBasicMaterial>(null)
  const line = useRef<THREE.LineBasicMaterial>(null)

  useFrame(({ clock }) => {
    if (status === 'Normal') return
    const rate = status === 'Fault' ? 4 : 2
    const pulse = 0.5 + 0.5 * Math.sin(clock.elapsedTime * rate)
    if (fill.current) fill.current.opacity = status === 'Fault' ? 0.16 + 0.14 * pulse : 0.1 + 0.08 * pulse
    if (line.current) line.current.opacity = 0.6 + 0.4 * pulse
  })

  const color = STATUS_COLOR[status]
  const lampPos: V3 = lamp ?? [size[0] / 2 - 0.14, -size[1] / 2 + 0.16, size[2] / 2 + 0.012]
  return (
    <group position={center} userData={{ componentId: id, status }}>
      {(status !== 'Normal' || selected) && (
        <group position={[0, base, 0]} rotation={[-Math.PI / 2, 0, 0]}>
          <mesh renderOrder={5} raycast={() => null}>
            <planeGeometry args={[size[0], size[2]]} />
            <meshBasicMaterial
              ref={fill}
              color={status !== 'Normal' ? color : '#3b82f6'}
              transparent
              opacity={status !== 'Normal' ? 0.2 : 0.1}
              depthWrite={false}
            />
          </mesh>
          <lineSegments geometry={outline} renderOrder={6} raycast={() => null}>
            <lineBasicMaterial
              ref={line}
              color={status !== 'Normal' ? color : '#3b82f6'}
              transparent
              opacity={status !== 'Normal' ? 1 : 0.7}
            />
          </lineSegments>
        </group>
      )}
      {/* Indicator lamp bolted to the assembly. */}
      <group position={lampPos}>
        <mesh castShadow raycast={() => null}>
          <boxGeometry args={[0.13, 0.085, 0.03]} />
          <meshStandardMaterial color="#25282d" metalness={0.4} roughness={0.55} />
        </mesh>
        <mesh position={[0, 0, 0.02]} rotation={[Math.PI / 2, 0, 0]} raycast={() => null}>
          <cylinderGeometry args={[0.027, 0.027, 0.02, 16]} />
          <meshStandardMaterial
            color={color}
            emissive={color}
            emissiveIntensity={status === 'Normal' ? 0.5 : 1.8}
            roughness={0.3}
          />
        </mesh>
      </group>
      {tag && status !== 'Normal' && (
        <Html
          position={[0, size[1] / 2 + 0.25, 0]}
          center
          zIndexRange={[20, 0]}
          style={{ pointerEvents: 'none' }}
        >
          <div className={`scene-tag scene-tag-${status.toLowerCase()}`} title={detail ?? undefined}>
            <b>{status === 'Fault' ? 'FAULT' : 'WARNING'}</b>
            <span>{COMPONENT_LABEL[id]}</span>
            {alarmCode && <span className="scene-tag-code">{alarmCode}</span>}
          </div>
        </Html>
      )}
    </group>
  )
}
