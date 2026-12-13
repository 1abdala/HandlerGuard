import { beforeEach, describe, expect, it } from 'vitest'
import { makeInvestigation } from '../test/fixtures'
import { useAgentStore } from './agentStore'

beforeEach(() => useAgentStore.setState({ investigation: null, proposals: [], historyVersion: 0 }))

describe('agentStore', () => {
  it('does not let a late "Running" HTTP response overwrite a completed run pushed over SignalR', () => {
    const done = makeInvestigation({ id: 'a', status: 'Completed' })
    useAgentStore.getState().setInvestigation(done)
    useAgentStore
      .getState()
      .setInvestigation(
        makeInvestigation({ id: 'a', status: 'Running', steps: [], report: null, proposal: null }),
      )
    expect(useAgentStore.getState().investigation?.status).toBe('Completed')
  })

  it('accepts a Running view of a different (new) run', () => {
    useAgentStore.getState().setInvestigation(makeInvestigation({ id: 'a', status: 'Completed' }))
    useAgentStore
      .getState()
      .setInvestigation(makeInvestigation({ id: 'b', status: 'Running', report: null, proposal: null }))
    expect(useAgentStore.getState().investigation?.id).toBe('b')
  })

  it('clears the investigation when set to null (new session)', () => {
    useAgentStore.getState().setInvestigation(makeInvestigation())
    useAgentStore.getState().setInvestigation(null)
    expect(useAgentStore.getState().investigation).toBeNull()
  })
})
