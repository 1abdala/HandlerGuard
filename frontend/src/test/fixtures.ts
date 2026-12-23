import type {
  AlarmInfo,
  ComponentId,
  MachineConfig,
  MachineSnapshot,
  MotionFrame,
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
    contactorEngaged: false,
    components: ALL_COMPONENTS.map((id) => ({ id, status: 'Normal', detail: null })),
    devices: [],
    activeAlarms: [],
    counters: { processed: 3, passed: 3, failed: 0, dropped: 0, pickFailures: 0, purged: 0 },
    recovery: null,
    injectedFault: null,
    motion: [makeMotion({ t: overrides.simTime ?? 10 })],
    ...overrides,
  }
}

export function makeMotion(overrides: Partial<MotionFrame> = {}): MotionFrame {
  return {
    t: 10,
    armX: 240,
    armZ: 0,
    vacuumOn: true,
    inspecting: false,
    trayX: 0,
    trayY: 0,
    contactorSlide: 0,
    contactorPress: 0,
    gateAngle: 0,
    device: null,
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

// ----- diagnostics fixtures -----
import type {
  AgentStep,
  DiagnosticReport,
  Investigation,
  RecoveryProposal,
  StoredReport,
} from '../types/diagnostics'

export function makeProposal(overrides: Partial<RecoveryProposal> = {}): RecoveryProposal {
  return {
    id: 7,
    sessionId: 1,
    faultEventId: 1,
    reportId: 3,
    action: 'ReplaceVacuumCup',
    actionName: 'Replace vacuum cup',
    description: 'Isolate the vacuum line, replace the suction cup, leak-test and verify hold vacuum.',
    risk: 'Low: simulated maintenance on an idle, faulted machine.',
    steps: ['Isolate vacuum line', 'Replace suction cup', 'Leak test', 'Verify hold vacuum'],
    reason: 'Vacuum leak at the pick-and-place arm. Confidence 0.88.',
    proposedBy: 'diagnostic-agent',
    status: 'Pending',
    proposedAt: '2026-01-01T08:01:00Z',
    decidedAt: null,
    decidedBy: null,
    decisionNote: null,
    executions: [],
    ...overrides,
  }
}

export function makeReport(overrides: Partial<DiagnosticReport> = {}): DiagnosticReport {
  return {
    generatedAt: '2026-01-01T08:00:59Z',
    sessionNumber: 1,
    simTime: 61,
    verdict: 'FaultIdentified',
    detectedIssue: 'Pick-and-place arm cannot hold vacuum',
    rootCauseKey: 'vacuum_leak_pick_arm',
    suspectedRootCause: 'Vacuum leak at the pick arm (worn suction cup or leaking line)',
    confidence: 0.88,
    confidenceLevel: 'High',
    affectedComponent: 'PickArm',
    evidence: [
      {
        source: 'CompareWithBaseline',
        metric: 'vacuum_hold_kpa',
        observation: 'Hold vacuum 38.2 kPa vs 70 kPa baseline (fault threshold 40)',
        value: 38.2,
        baseline: 70,
        severity: 'Fault',
        supports: 'supports',
      },
      {
        source: 'CompareWithBaseline',
        metric: 'positioning_error_um',
        observation: 'Positioning error 6.1 µm is normal',
        value: 6.1,
        baseline: 6,
        severity: 'Normal',
        supports: 'ruled_out',
      },
    ],
    relevantAlarms: [
      {
        id: 4,
        code: 'VAC_LEAK',
        severity: 'Fault',
        component: 'PickArm',
        message: 'Vacuum leak',
        raisedAtSimTime: 60,
        active: true,
      },
    ],
    recommendedActions: ['Replace the vacuum cup', 'Leak-test the line'],
    recommendedRecovery: 'ReplaceVacuumCup',
    operationalImpact: 'Production halted; 1 device held.',
    limitations: [],
    hypotheses: [],
    explanation: 'Hold vacuum fell to 38.2 kPa against a 70 kPa baseline, consistent with a leak.',
    ...overrides,
  }
}

export function makeStep(index: number, overrides: Partial<AgentStep> = {}): AgentStep {
  return {
    index,
    kind: 'tool',
    title: 'GetMachineState',
    detail: 'Faulted · 2 active alarms',
    status: 'ok',
    at: '2026-01-01T08:00:50Z',
    durationMs: 3.4,
    ...overrides,
  }
}

export function makeInvestigation(overrides: Partial<Investigation> = {}): Investigation {
  const stored: StoredReport = {
    id: 3,
    sessionId: 1,
    faultEventId: 1,
    createdAt: '2026-01-01T08:01:00Z',
    mode: 'Deterministic',
    narrativeSource: 'deterministic',
    narrativeNote: null,
    llmModel: null,
    report: makeReport(),
    steps: [],
  }
  return {
    id: 'inv-1',
    status: 'Completed',
    startedAt: '2026-01-01T08:00:50Z',
    requestedBy: 'operator',
    steps: [makeStep(1), makeStep(2, { title: 'QueryTelemetry(vacuum_hold_kpa, 30s)' })],
    report: stored,
    proposal: {
      created: true,
      proposalId: '7',
      action: 'ReplaceVacuumCup',
      status: 'Pending',
      rejectionCode: null,
      message: 'Pending proposal created.',
      requiresOperatorApproval: true,
    },
    error: null,
    ...overrides,
  }
}
