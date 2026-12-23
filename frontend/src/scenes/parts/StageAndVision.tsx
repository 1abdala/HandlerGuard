import { useFrame } from '@react-three/fiber'
import { useRef } from 'react'
import * as THREE from 'three'
import { getLatestSnapshot } from '../../store/liveState'
import { useMachineStore } from '../../store/machineStore'
import { motion } from '../../store/motion'
import type { Builder } from '../build'
import { DECK_Y, type Layout, WORK_Y, componentBounds, toSceneX } from '../layout'
import { nestOffset } from '../nest'
import { sceneProbe } from '../sceneProbe'
import { ContactShadow } from '../Studio'
import { Static } from './Static'
import { StatusMarker } from './StatusMarker'

const LIGHT = { Normal: '#9fe8c0', Warning: '#ffb020', Fault: '#ff3b30' } as const

/** Fixed part of the positioning stage: pedestal, base plate, lower slides, rotary table and drive motors. */
function buildStageBase(b: Builder): void {
  b.box('graphite', [0, -0.385, 0], [1.5, 0.33, 1.5], 0.025)
  b.box('aluDark', [0, -0.205, 0], [1.3, 0.03, 1.3], 0.01)
  b.box('alu', [0, -0.15, 0], [1.1, 0.08, 1.1], 0.015)
  for (const sz of [-1, 1]) b.box('steel', [0, -0.098, sz * 0.46], [1.0, 0.025, 0.03], 0.005)
  b.box('graphite', [0, -0.075, 0], [0.9, 0.03, 0.9], 0.012)
  b.cyl('steel', [0, -0.03, 0], 0.42, 0.06, 'y', 48)
  for (let i = 0; i < 24; i++) {
    const a = (i / 24) * Math.PI * 2
    b.box('black', [Math.cos(a) * 0.405, 0.002, Math.sin(a) * 0.405], [0.012, 0.004, 0.04], 0, [0, -a, 0])
  }
  // axis motors with flanges and cables
  b.cyl('graphite', [0.93, -0.12, 0.25], 0.1, 0.3, 'x', 24)
  b.cyl('aluDark', [0.78, -0.12, 0.25], 0.115, 0.03, 'x', 24)
  b.cyl('graphite', [-0.25, -0.12, 0.93], 0.1, 0.3, 'z', 24)
  b.cyl('aluDark', [-0.25, -0.12, 0.78], 0.115, 0.03, 'z', 24)
  b.tube(
    'black',
    [
      [1.08, -0.12, 0.25],
      [1.2, -0.25, 0.0],
      [1.0, -0.5, -0.8],
      [0.6, -0.5, -1.5],
    ],
    0.012,
    24,
  )
  b.tube(
    'black',
    [
      [-0.25, -0.12, 1.08],
      // down the side of the pedestal: the deck next to it is where a dropped device lands
      [-0.55, -0.3, 1.08],
      [-0.78, -0.5, 0.85],
      [-0.78, -0.5, 0.4],
      [-0.78, -0.5, -1.5],
    ],
    0.012,
    24,
  )
}

/** The top plate that carries the device; it jitters in proportion to the *measured* positioning error. */
function buildNest(b: Builder): void {
  b.cyl('aluDark', [0, 0.008, 0], 0.2, 0.05, 'y', 32)
  b.box('alu', [0, WORK_Y - 0.0325, 0], [0.66, 0.065, 0.66], 0.014)
  b.box('black', [0, WORK_Y + 0.0006, 0], [0.26, 0.002, 0.26], 0.003)
  for (const sx of [-1, 1]) {
    for (const sz of [-1, 1]) {
      b.cyl('steel', [sx * 0.125, WORK_Y + 0.02, sz * 0.125], 0.014, 0.04, 'y', 12)
      b.cyl('graphite', [sx * 0.29, WORK_Y + 0.003, sz * 0.29], 0.018, 0.006, 'y', 12)
    }
  }
}

/** Camera column, bracket and body. Built around the camera axis (+y points at the lens). */
function buildColumn(b: Builder): void {
  b.extrusion('alu', [0, 0.55, -1.45], 2.2, 'y', 0.13)
  b.box('aluDark', [0, DECK_Y + 0.02, -1.45], [0.3, 0.04, 0.3], 0.01)
  b.box('alu', [0, 1.55, -1.05], [0.1, 0.1, 0.82], 0.01)
  b.box('alu', [0, 1.55, -1.45], [0.2, 0.2, 0.2], 0.012)
  b.box('graphite', [0, 1.4, -0.66], [0.07, 0.3, 0.09], 0.01)
}
function buildCamera(b: Builder): void {
  b.cyl('graphite', [0, -0.06, 0], 0.115, 0.6, 'y', 32)
  b.cyl('aluDark', [0, -0.37, 0], 0.095, 0.05, 'y', 28)
  b.box('black', [0, -0.3, -0.12], [0.07, 0.11, 0.06], 0.012)
  b.cyl('aluDark', [0, 0.27, 0], 0.13, 0.05, 'y', 32)
  b.cyl('steel', [0, 0.31, 0], 0.095, 0.04, 'y', 32)
}

/** Positioning stage with alignment nest, plus the vision camera that inspects the device on it. */
export function StageAndVision({ layout }: { layout: Layout }) {
  const x = toSceneX(layout.stageX)
  const plate = useRef<THREE.Group>(null)
  const beam = useRef<THREE.Mesh>(null)
  const lens = useRef<THREE.MeshStandardMaterial>(null)
  const ring = useRef<THREE.MeshStandardMaterial>(null)
  const focusOn = useMachineStore((s) => s.focusOn)
  const stageBounds = componentBounds('PositioningStage', layout)
  const camBounds = componentBounds('VisionCamera', layout)

  useFrame(({ clock }) => {
    const snap = getLatestSnapshot()
    if (!snap) return
    const pose = motion.pose
    if (!pose) return
    // The camera works once the arm is out of its view.
    const inspecting = pose.inspecting
    // The alignment plate jitters in proportion to the *measured* positioning error (exaggerated for visibility).
    if (plate.current) {
      // It stands still while the arm is down at the nest, and a device lying on it moves with it (see Devices).
      const armHere = Math.abs(pose.armX - layout.stageX) < 40
      const free = armHere ? Math.max(0, 1 - pose.armZ / 15) : 1
      const err = snap.telemetry.positioningErrorUm * 0.0018 * free * (inspecting ? 1 : 0.35)
      nestOffset.x = Math.sin(clock.elapsedTime * 9) * err
      nestOffset.z = Math.cos(clock.elapsedTime * 7) * err
      plate.current.position.set(nestOffset.x, 0, nestOffset.z)
    }
    const visionStatus = snap.components.find((c) => c.id === 'VisionCamera')?.status ?? 'Normal'
    if (beam.current) {
      beam.current.visible = inspecting || snap.stepId === 'Recovery'
      const m = beam.current.material as THREE.MeshBasicMaterial
      m.color.set(LIGHT[visionStatus])
      m.opacity = 0.1 + 0.07 * Math.sin(clock.elapsedTime * 12)
    }
    if (ring.current) {
      ring.current.emissive.set(LIGHT[visionStatus])
      ring.current.emissiveIntensity = inspecting ? 2.4 : 0.25
    }
    if (lens.current) lens.current.emissiveIntensity = inspecting ? 0.8 : 0.05
    sceneProbe.inspectBeam = inspecting
  })

  // Camera aims from its lens at the middle of the stage nest.
  const camPos = new THREE.Vector3(0, 1.1, -0.62)
  const aim = new THREE.Vector3(0, WORK_Y, 0).sub(camPos).normalize()
  const camQuat = new THREE.Quaternion().setFromUnitVectors(new THREE.Vector3(0, 1, 0), aim)
  const camEuler = new THREE.Euler().setFromQuaternion(camQuat)
  const lensPos = camPos.clone().addScaledVector(aim, 0.335)
  const beamLen = lensPos.distanceTo(new THREE.Vector3(0, WORK_Y, 0))
  const beamMid = lensPos.clone().lerp(new THREE.Vector3(0, WORK_Y, 0), 0.5)
  const beamQuat = new THREE.Quaternion().setFromUnitVectors(new THREE.Vector3(0, 1, 0), aim.clone().negate())
  const beamEuler = new THREE.Euler().setFromQuaternion(beamQuat)

  return (
    <group position={[x, 0, 0]}>
      <group name="stage" onClick={(e) => (e.stopPropagation(), focusOn('PositioningStage'))}>
        <Static build={buildStageBase} pickable />
        <group ref={plate} name="nest">
          <Static build={buildNest} pickable />
        </group>
        <ContactShadow position={[0, DECK_Y + 0.012, 0]} size={[2.2, 2.2]} opacity={0.3} />
        <StatusMarker
          id="PositioningStage"
          bounds={{ ...stageBounds, center: [0, stageBounds.center[1], stageBounds.center[2]] }}
          lamp={[0.52, -0.3, 0.77]}
        />
      </group>
      <group name="camera" onClick={(e) => (e.stopPropagation(), focusOn('VisionCamera'))}>
        <Static build={buildColumn} pickable />
        <group position={camPos} rotation={camEuler}>
          <Static build={buildCamera} pickable />
          <mesh position={[0, 0.335, 0]}>
            <cylinderGeometry args={[0.075, 0.075, 0.012, 32]} />
            <meshStandardMaterial
              ref={lens}
              color="#05070a"
              metalness={0.6}
              roughness={0.1}
              emissive="#7be0ff"
              emissiveIntensity={0.05}
            />
          </mesh>
          <mesh position={[0, 0.3, 0]} rotation={[Math.PI / 2, 0, 0]}>
            <torusGeometry args={[0.118, 0.018, 12, 40]} />
            <meshStandardMaterial
              ref={ring}
              color="#e8ecf0"
              roughness={0.4}
              emissive="#9fe8c0"
              emissiveIntensity={0.25}
            />
          </mesh>
        </group>
        <mesh ref={beam} position={beamMid} rotation={beamEuler} visible={false} raycast={() => null}>
          <coneGeometry args={[0.24, beamLen, 28, 1, true]} />
          <meshBasicMaterial
            color="#9fe8c0"
            transparent
            opacity={0.12}
            depthWrite={false}
            side={THREE.DoubleSide}
          />
        </mesh>
        <StatusMarker
          id="VisionCamera"
          bounds={{ ...camBounds, center: [0, camBounds.center[1], camBounds.center[2]] }}
          lamp={[0.2, -0.34, 0.47]}
        />
      </group>
    </group>
  )
}
