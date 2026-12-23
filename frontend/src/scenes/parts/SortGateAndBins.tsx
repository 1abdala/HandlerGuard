import { Html } from '@react-three/drei'
import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import type * as THREE from 'three'
import { useMachineStore } from '../../store/machineStore'
import { motion } from '../../store/motion'
import type { Builder } from '../build'
import {
  BIN_FLOOR_Y,
  DECK_Y,
  DEFAULT_LAYOUT,
  GATE_HALF_LENGTH,
  GATE_PIVOT_Y,
  GATE_SURFACE,
  type Layout,
  componentBounds,
  toSceneX,
  toSceneZ,
} from '../layout'
import { sceneProbe } from '../sceneProbe'
import { ContactShadow } from '../Studio'
import { Static } from './Static'
import { StatusMarker } from './StatusMarker'

/** Gate pedestal, pivot bearings and the pneumatic actuator. */
function buildGateBase(b: Builder): void {
  b.box('graphite', [0, -0.25, 0], [0.9, 0.6, 0.46], 0.025)
  for (const sx of [-1, 1]) b.box('alu', [sx * 0.4, 0.12, 0], [0.08, 0.16, 0.14], 0.012)
  b.cyl('steel', [0, GATE_PIVOT_Y, 0], 0.014, 0.9, 'x', 14)
  // rotary actuator on the shaft
  b.cyl('alu', [0.5, GATE_PIVOT_Y, 0], 0.05, 0.12, 'x', 20)
  b.box('black', [0.52, GATE_PIVOT_Y - 0.075, 0], [0.06, 0.06, 0.06], 0.01)
}

/** The flap: tilts towards the bin chosen by the simulator. */
function buildFlap(b: Builder): void {
  b.box('alu', [0, GATE_SURFACE - 0.015, 0], [0.56, 0.03, 2 * GATE_HALF_LENGTH], 0.008)
  for (const sx of [-1, 1])
    b.box('graphite', [sx * 0.29, GATE_SURFACE + 0.025, 0], [0.025, 0.07, 2 * GATE_HALF_LENGTH], 0.006)
}

/** Collection drawer: pedestal, tray, three high walls and a low lip on the gate side. `dir` is +1 for the pass bin. */
function buildBin(b: Builder, dir: number, trim: 'pass' | 'fail'): void {
  const f = BIN_FLOOR_Y
  const pedestal = f - 0.02 - DECK_Y
  b.box('graphite', [0, DECK_Y + pedestal / 2, 0], [0.82, pedestal, 0.82], 0.02)
  b.box('grey', [0, f - 0.01, 0], [0.76, 0.02, 0.76], 0.006)
  b.box('grey', [0, f + 0.06, dir * 0.37], [0.76, 0.14, 0.025], 0.006)
  for (const sx of [-1, 1]) b.box('grey', [sx * 0.37, f + 0.06, 0], [0.025, 0.14, 0.76], 0.006)
  b.box('grey', [0, f + 0.01, -dir * 0.37], [0.76, 0.04, 0.025], 0.006)
  b.box('alu', [0, f + 0.08, dir * 0.405], [0.34, 0.03, 0.04], 0.012)
  void trim
}

function Bin({
  id,
  x,
  z,
  color,
  label,
  lamp,
}: {
  id: 'PassBin' | 'FailBin'
  x: number
  z: number
  color: string
  label: string
  lamp: [number, number, number]
}) {
  const focusOn = useMachineStore((s) => s.focusOn)
  const dir = z >= 0 ? 1 : -1
  const layoutBounds = componentBounds(id, DEFAULT_LAYOUT)
  const build = id === 'PassBin' ? buildPassBin : buildFailBin
  return (
    <group name={id} position={[x, 0, z]} onClick={(e) => (e.stopPropagation(), focusOn(id))}>
      <Static build={build} pickable />
      <mesh position={[0, BIN_FLOOR_Y + 0.131, dir * 0.37]}>
        <boxGeometry args={[0.76, 0.012, 0.03]} />
        <meshStandardMaterial color={color} emissive={color} emissiveIntensity={0.35} roughness={0.5} />
      </mesh>
      <Html position={[0, 0.0, dir * 0.55]} center zIndexRange={[20, 0]} style={{ pointerEvents: 'none' }}>
        <div className="scene-label scene-label-bin" style={{ borderColor: color }}>
          {label}
        </div>
      </Html>
      <StatusMarker
        id={id}
        bounds={{ ...layoutBounds, center: [0, layoutBounds.center[1], 0] }}
        tag={false}
        lamp={lamp}
      />
    </group>
  )
}
const buildPassBin = (b: Builder) => buildBin(b, 1, 'pass')
const buildFailBin = (b: Builder) => buildBin(b, -1, 'fail')

/** Tilting sort gate and the two output bins. Gate angle is driven by the simulator's sort decision. */
export function SortGateAndBins({ layout }: { layout: Layout }) {
  const x = toSceneX(layout.gateX)
  const tilt = useRef<THREE.Group>(null)
  const focusOn = useMachineStore((s) => s.focusOn)
  const gateBounds = componentBounds('SortGate', layout)

  useFrame(() => {
    const pose = motion.pose
    if (!pose || !tilt.current) return
    tilt.current.rotation.x = pose.gateAngle
    sceneProbe.gateAngle = pose.gateAngle
  })

  const z = toSceneZ(layout.binOffsetY)
  return (
    <group>
      <group name="gate" position={[x, 0, 0]} onClick={(e) => (e.stopPropagation(), focusOn('SortGate'))}>
        <Static build={buildGateBase} pickable />
        <group ref={tilt} name="flap" position={[0, GATE_PIVOT_Y, 0]}>
          <Static build={buildFlap} pickable />
        </group>
        <StatusMarker
          id="SortGate"
          bounds={{ ...gateBounds, center: [0, gateBounds.center[1], 0] }}
          tag={false}
          lamp={[0.3, -0.36, 0.27]}
        />
      </group>
      <Bin id="PassBin" x={x} z={z} color="#22c55e" label="PASS" lamp={[0.3, -0.45, 0.43]} />
      <Bin id="FailBin" x={x} z={-z} color="#ff3b30" label="FAIL" lamp={[0.3, -0.45, -0.43]} />
      <ContactShadow position={[x, DECK_Y + 0.012, 0]} size={[1.9, 2.9]} opacity={0.3} />
    </group>
  )
}
