import type {
  AlarmInfo,
  ComponentId,
  MachineConfig,
  MachineSnapshot,
  TelemetrySample,
} from '../types/machine'

export const CONFIG: MachineConfig = {
  baselines: {
    vacuumHoldKpa: 70,
    positioningErrorUm: 6,
    motorTypicalA: 1.1,
    temperatureC: 40,
    visionResponseMs: 120,
    cycleTimeSec: 11.8,
  },
  thresholds: {
    vacuumWarnKpa: 55,
    vacuumFaultKpa: 40,
    positioningWarnUm: 25,
    positioningFaultUm: 50,
    motorWarnA: 1.9,
    temperatureWarnC: 45,
    visionWarnMs: 400,
    visionTimeoutMs: 1000,
    cycleTimeWarnSec: 12.5,
  },
  layout: {
    trayX: 0,
    stageX: 240,
    socketX: 480,
    gateX: 680,
    binOffsetY: 65,
    pickZ: 78,
    placeZ: 78,
    gripperTopHeight: 90,
    trayCapacity: 12,
  },
}

export const ALL_COMPONENTS: ComponentId[] = [
  'InputTray',
  'PickArm',
  'GantryAxis',
  'PositioningStage',
  'VisionCamera',
  'TestSocket',
  'SortGate',
  'PassBin',
  'FailBin',
]

export function makeSample(overrides: Partial<TelemetrySample> = {}): TelemetrySample {
  return {
    simTime: 10,
    timestamp: '2026-01-01T08:00:10Z',
    vacuumKpa: 70,
    vacuumOn: true,
    vacuumStable: true,
    motorCurrentA: 1.05,
    axisX: 240,
    axisZ: 0,
    positioningErrorUm: 6,
    temperatureC: 40,
    visionResponseMs: 120,
    cycleTimeSec: 11.5,
    pickSuccessRatePct: 100,
    lastPickOk: true,
    testStatus: 'None',
    availabilityPct: 100,
    available: true,
    ...overrides,
  }
}

export function makeAlarm(overrides: Partial<AlarmInfo> = {}): AlarmInfo {
  return {
    id: 1,
    code: 'VAC_LOW',
    severity: 'Warning',
    component: 'PickArm',
    message: 'Hold vacuum low: 52.0 kPa',
    raisedAtSimTime: 12,
    raisedAt: '2026-01-01T08:00:12Z',
    active: true,
    clearedAtSimTime: null,
    clearedAt: null,
    clearReason: null,
    ...overrides,
  }
}

export function makeSnapshot(overrides: Partial<MachineSnapshot> = {}): MachineSnapshot {
  return {
    sequence: 100,
    sessionNumber: 1,
    mode: 'Running',
    state: 'Moving',
    step: 'Moving to test socket',
    stepId: 'MoveToSocket',
    simTime: 10,
    timestamp: '2026-01-01T08:00:10Z',
    speedMultiplier: 1,
    telemetry: makeSample(),
    arm: { x: 240, z: 0, vacuumOn: true, carryingDeviceId: 'D-0001' },
    tray: { trayNumber: 1, offsetX: 0, offsetY: 0, remaining: 11, capacity: 12 },
    sortGate: 'Neutral',
    socketLidClosed: false,
    components: ALL_COMPONENTS.map((id) => ({ id, status: 'Normal', detail: null })),
    devices: [],
    activeAlarms: [],
    counters: { processed: 3, passed: 3, failed: 0, dropped: 0, pickFailures: 0, purged: 0 },
    recovery: null,
    injectedFault: null,
    ...overrides,
  }
}

export function withComponentStatus(
  snapshot: MachineSnapshot,
  id: ComponentId,
  status: 'Warning' | 'Fault',
  detail: string,
): MachineSnapshot {
  return {
    ...snapshot,
    components: snapshot.components.map((c) => (c.id === id ? { ...c, status, detail } : c)),
  }
}
