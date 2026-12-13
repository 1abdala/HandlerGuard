import { beforeEach, describe, expect, it } from 'vitest'
import { makeSample, makeSnapshot } from '../test/fixtures'
import { CHART_WINDOW_POINTS, useMachineStore } from './machineStore'

const reset = () =>
  useMachineStore.setState({
    view: null,
    telemetry: [],
    events: [],
    selected: null,
    focus: { target: 'Overview', token: 0 },
    commandError: null,
    config: null,
    alarmHistory: [],
  })

describe('machineStore', () => {
  beforeEach(reset)

  it('appends a chart point at most every 0.45 simulated seconds while running', () => {
    const { setView } = useMachineStore.getState()
    setView(makeSnapshot({ telemetry: makeSample({ simTime: 1 }) }))
    setView(makeSnapshot({ telemetry: makeSample({ simTime: 1.2 }) }))
    setView(makeSnapshot({ telemetry: makeSample({ simTime: 1.6 }) }))
    expect(useMachineStore.getState().telemetry.map((s) => s.simTime)).toEqual([1, 1.6])
  })

  it('does not record chart points while stopped or paused', () => {
    useMachineStore
      .getState()
      .setView(makeSnapshot({ mode: 'Paused', telemetry: makeSample({ simTime: 5 }) }))
    expect(useMachineStore.getState().telemetry).toHaveLength(0)
  })

  it('caps the rolling chart buffer', () => {
    const { setView } = useMachineStore.getState()
    for (let i = 0; i < CHART_WINDOW_POINTS + 50; i++)
      setView(makeSnapshot({ telemetry: makeSample({ simTime: i }) }))
    const t = useMachineStore.getState().telemetry
    expect(t).toHaveLength(CHART_WINDOW_POINTS)
    expect(t[t.length - 1].simTime).toBe(CHART_WINDOW_POINTS + 49)
  })

  it('drops stale chart history when simulated time restarts after a reset', () => {
    const { setView } = useMachineStore.getState()
    setView(makeSnapshot({ telemetry: makeSample({ simTime: 100 }) }))
    setView(makeSnapshot({ telemetry: makeSample({ simTime: 0.5 }) }))
    expect(useMachineStore.getState().telemetry.map((s) => s.simTime)).toEqual([0.5])
  })

  it('does not overwrite live history with the prefill fetched after a reconnect', () => {
    const { setView, setTelemetry } = useMachineStore.getState()
    setView(makeSnapshot({ telemetry: makeSample({ simTime: 50 }) }))
    setTelemetry([makeSample({ simTime: 1 })])
    expect(useMachineStore.getState().telemetry.map((s) => s.simTime)).toEqual([50])
  })

  it('ignores duplicate events and caps the event log', () => {
    const { pushEvent } = useMachineStore.getState()
    const e = {
      id: 1,
      simTime: 1,
      timestamp: '',
      type: 'X',
      message: 'm',
      state: 'Idle' as const,
      component: null,
      code: null,
    }
    pushEvent(e)
    pushEvent(e)
    expect(useMachineStore.getState().events).toHaveLength(1)
    for (let i = 2; i < 400; i++) pushEvent({ ...e, id: i })
    expect(useMachineStore.getState().events.length).toBeLessThanOrEqual(150)
  })

  it('focusing a component selects it and bumps the focus token; Overview clears the selection', () => {
    const { focusOn } = useMachineStore.getState()
    focusOn('TestSocket')
    expect(useMachineStore.getState().selected).toBe('TestSocket')
    expect(useMachineStore.getState().focus).toEqual({ target: 'TestSocket', token: 1 })
    focusOn('Overview')
    expect(useMachineStore.getState().selected).toBeNull()
    expect(useMachineStore.getState().focus.token).toBe(2)
  })
})
