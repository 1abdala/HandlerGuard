import { beforeEach, describe, expect, it } from 'vitest'
import { makeInvestigation, makeProposal } from '../test/fixtures'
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

  it('never lets an older proposal state overwrite a newer one (HTTP response arriving after the SignalR push)', () => {
    const { upsertProposal } = useAgentStore.getState()
    upsertProposal(makeProposal({ id: 7, status: 'Succeeded' }))

    // The approve response was produced while the recovery was still running but is delivered last.
    upsertProposal(makeProposal({ id: 7, status: 'Executing' }))
    upsertProposal(makeProposal({ id: 7, status: 'Pending' }))

    expect(useAgentStore.getState().proposals.find((p) => p.id === 7)?.status).toBe('Succeeded')
  })

  it('still applies forward progress and independent proposals', () => {
    const { upsertProposal } = useAgentStore.getState()
    upsertProposal(makeProposal({ id: 1, status: 'Pending' }))
    upsertProposal(makeProposal({ id: 1, status: 'Executing' }))
    upsertProposal(makeProposal({ id: 2, status: 'Pending' }))
    upsertProposal(makeProposal({ id: 1, status: 'Failed' }))

    const byId = Object.fromEntries(useAgentStore.getState().proposals.map((p) => [p.id, p.status]))
    expect(byId).toEqual({ 1: 'Failed', 2: 'Pending' })
  })

  it('prefers the record with more execution attempts when statuses are equal', () => {
    const { upsertProposal } = useAgentStore.getState()
    const attempt = { attempt: 1, startedAt: 'x', completedAt: 'y', success: false, result: 'no' }
    upsertProposal(makeProposal({ id: 3, status: 'Failed', executions: [attempt] }))
    upsertProposal(makeProposal({ id: 3, status: 'Failed', executions: [] }))

    expect(useAgentStore.getState().proposals[0].executions).toHaveLength(1)
  })
})
