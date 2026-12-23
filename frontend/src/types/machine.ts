/** Contracts mirrored from the backend (HandlerGuard.Core.Simulation). Enums are serialised as strings. */

export type MachineState =
  'Idle' | 'Loading' | 'Picking' | 'Moving' | 'Testing' | 'Sorting' | 'Faulted' | 'Recovering'
export type SimulationMode = 'Stopped' | 'Running' | 'Paused'
export type ComponentId =
  | 'InputTray'
  | 'PickArm'
  | 'GantryAxis'
  | 'PositioningStage'
  | 'VisionCamera'
  | 'TestSocket'
  | 'SortGate'
  | 'PassBin'
  | 'FailBin'
export type ComponentStatus = 'Normal' | 'Warning' | 'Fault'
export type AlarmSeverity = 'Info' | 'Warning' | 'Fault'
export type TestStatus = 'None' | 'InProgress' | 'Pass' | 'Fail'
export type DeviceLocation =
  'Tray' | 'Gripper' | 'Stage' | 'Socket' | 'Gate' | 'PassBin' | 'FailBin' | 'Dropped'
export type DeviceStatus =
  'Queued' | 'Picked' | 'Inspected' | 'Testing' | 'Passed' | 'Failed' | 'Held' | 'Dropped' | 'Purged'
export type SortGatePosition = 'Neutral' | 'Pass' | 'Fail'
export type StepId =
  | 'TrayIndex'
  | 'PickDescend'
  | 'VacuumGrip'
  | 'PickAscend'
  | 'MoveToStage'
  | 'PlaceStage'
  | 'AlignInspect'
  | 'RegripStage'
  | 'MoveToSocket'
  | 'PlaceSocket'
  | 'Test'
  | 'PickSocket'
  | 'MoveToGate'
  | 'ReleaseGate'
  | 'GateSlide'
export type FaultType = 'VacuumLeak' | 'AxisDrift' | 'VisionTimeout'

export interface TelemetrySample {
  simTime: number
  timestamp: string
  vacuumKpa: number
  vacuumOn: boolean
  vacuumStable: boolean
  motorCurrentA: number
  axisX: number
  axisZ: number
  positioningErrorUm: number
  temperatureC: number
  visionResponseMs: number
  cycleTimeSec: number
  pickSuccessRatePct: number
  lastPickOk: boolean
  testStatus: TestStatus
  availabilityPct: number
  available: boolean
}

export interface AlarmInfo {
  id: number
  code: string
  severity: AlarmSeverity
  component: ComponentId
  message: string
  raisedAtSimTime: number
  raisedAt: string
  active: boolean
  clearedAtSimTime: number | null
  clearedAt: string | null
  clearReason: string | null
}

export interface MachineEvent {
  id: number
  simTime: number
  timestamp: string
  type: string
  message: string
  state: MachineState
  component: ComponentId | null
  code: string | null
}

export interface DeviceSnapshot {
  id: string
  location: DeviceLocation
  status: DeviceStatus
  x: number
  y: number
  z: number
}

export interface ComponentSnapshot {
  id: ComponentId
  status: ComponentStatus
  detail: string | null
}

export interface RecoverySnapshot {
  action: string
  stepName: string
  stepIndex: number
  stepCount: number
  progress: number
  attempt: number
}

/** The one device that is not lying in the tray, in a bin or on the deck. `tilt` is in radians about the X axis. */
export interface MovingDevice extends DeviceSnapshot {
  tilt: number
}

/** Where every moving part was at the end of one simulator tick (mm, radians; contactor values run from 0 to 1). */
export interface MotionFrame {
  t: number
  armX: number
  armZ: number
  vacuumOn: boolean
  inspecting: boolean
  trayX: number
  trayY: number
  contactorSlide: number
  contactorPress: number
  gateAngle: number
  device: MovingDevice | null
}

export interface MachineSnapshot {
  sequence: number
  sessionNumber: number
  mode: SimulationMode
  state: MachineState
  step: string
  stepId: StepId | 'Recovery'
  simTime: number
  timestamp: string
  speedMultiplier: number
  telemetry: TelemetrySample
  arm: { x: number; z: number; vacuumOn: boolean; carryingDeviceId: string | null }
  tray: { trayNumber: number; offsetX: number; offsetY: number; remaining: number; capacity: number }
  sortGate: SortGatePosition
  contactorEngaged: boolean
  components: ComponentSnapshot[]
  devices: DeviceSnapshot[]
  activeAlarms: AlarmInfo[]
  counters: {
    processed: number
    passed: number
    failed: number
    dropped: number
    pickFailures: number
    purged: number
  }
  recovery: RecoverySnapshot | null
  injectedFault: { type: FaultType; injectedAtSimTime: number; recoveryFailsOnce: boolean } | null
  /** Every tick since the previous snapshot. */
  motion: MotionFrame[]
}

export interface MachineConfig {
  baselines: {
    vacuumHoldKpa: number
    positioningErrorUm: number
    motorTypicalA: number
    temperatureC: number
    visionResponseMs: number
    cycleTimeSec: number
  }
  thresholds: {
    vacuumWarnKpa: number
    vacuumFaultKpa: number
    positioningWarnUm: number
    positioningFaultUm: number
    motorWarnA: number
    temperatureWarnC: number
    visionWarnMs: number
    visionTimeoutMs: number
    cycleTimeWarnSec: number
  }
  layout: {
    trayX: number
    stageX: number
    socketX: number
    gateX: number
    binOffsetY: number
    pickZ: number
    placeZ: number
    gripperTopHeight: number
    trayCapacity: number
  }
}

export interface FaultCatalogEntry {
  type: FaultType
  name: string
  description: string
  component: ComponentId
  expectedSymptoms: string[]
  recoveryAction: string
}
