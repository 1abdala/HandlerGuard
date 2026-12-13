import { Html } from '@react-three/drei'
import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import type { Builder } from '../build'
import { DECK_Y, type Layout, componentBounds, toSceneX, toSceneZ } from '../layout'
import { sceneProbe } from '../sceneProbe'
import { ContactShadow } from '../Studio'
import { Static } from './Static'
import { StatusMarker } from './StatusMarker'

const GATE_TILT = 0.42
const GATE_Y = 0.085

/** Gate pedestal, pivot bearings and the pneumatic actuator. */
function buildGateBase(b: Builder): void {
  b.box('graphite', [0, -0.25, 0], [0.9, 0.6, 0.46], 0.025)
  for (const sx of [-1, 1]) b.box('alu', [sx * 0.4, 0.04, 0], [0.08, 0.1, 0.16], 0.012)
  b.cyl('steel', [0, GATE_Y, 0], 0.018, 0.9, 'x', 14)
  b.cyl('alu', [0.0, -0.05, 0.26], 0.045, 0.28, 'z', 20)
  b.cyl('steel', [0.0, -0.05, 0.43], 0.014, 0.1, 'z', 12)
  b.box('graphite', [0, -0.05, 0.2], [0.14, 0.12, 0.06], 0.012)
}

/** The flap: tilts towards the bin chosen by the simulator. */
function buildFlap(b: Builder): void {
  b.box('alu', [0, 0.0, 0], [0.56, 0.03, 0.64], 0.008)
  for (const sx of [-1, 1]) b.box('graphite', [sx * 0.29, 0.04, 0], [0.025, 0.07, 0.64], 0.006)
}

/** Collection drawer: pedestal, tray, three high walls and a low lip on the gate side. `dir` is +1 for the pass bin. */
function buildBin(b: Builder, dir: number, trim: 'pass' | 'fail'): void {
  b.box('graphite', [0, -0.28, 0], [0.82, 0.55, 0.82], 0.02)
  b.box('grey', [0, 0.01, 0], [0.76, 0.02, 0.76], 0.006)
  b.box('grey', [0, 0.08, dir * 0.37], [0.76, 0.14, 0.025], 0.006)
  for (const sx of [-1, 1]) b.box('grey', [sx * 0.37, 0.08, 0], [0.025, 0.14, 0.76], 0.006)
  b.box('grey', [0, 0.03, -dir * 0.37], [0.76, 0.04, 0.025], 0.006)
  b.box('alu', [0, 0.1, dir * 0.405], [0.34, 0.03, 0.04], 0.012)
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
  const layoutBounds = componentBounds(id, {
    trayX: 0,
    stageX: 240,
    socketX: 480,
    gateX: 680,
    binOffsetY: 65,
    pickZ: 78,
    placeZ: 78,
    gripperTopHeight: 90,
    trayCapacity: 12,
  })
  const build = id === 'PassBin' ? buildPassBin : buildFailBin
  return (
    <group position={[x, 0, z]} onClick={(e) => (e.stopPropagation(), focusOn(id))}>
      <Static build={build} pickable />
      <mesh position={[0, 0.151, dir * 0.37]}>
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
  const angle = useRef(0)
  const focusOn = useMachineStore((s) => s.focusOn)
  const gateBounds = componentBounds('SortGate', layout)

  useFrame((_, dt) => {
    const snap = getLatestSnapshot()
    if (!snap || !tilt.current) return
    const target = snap.sortGate === 'Pass' ? GATE_TILT : snap.sortGate === 'Fail' ? -GATE_TILT : 0
    angle.current = THREE.MathUtils.damp(angle.current, target, 9, dt)
    tilt.current.rotation.x = angle.current
    sceneProbe.gateAngle = angle.current
  })

  const z = toSceneZ(layout.binOffsetY)
  return (
    <group>
      <group position={[x, 0, 0]} onClick={(e) => (e.stopPropagation(), focusOn('SortGate'))}>
        <Static build={buildGateBase} pickable />
        <group ref={tilt} position={[0, GATE_Y - 0.015, 0]}>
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
