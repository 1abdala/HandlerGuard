import { render, screen, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { makeInvestigation } from '../test/fixtures'
import type { AlarmView } from '../types/diagnostics'
import { groupAlarms } from './alarmGroups'
import { ReportView } from './ReportView'

let nextId = 1
const alarm = (code: string, overrides: Partial<AlarmView> = {}): AlarmView => {
  const id = nextId++
  return {
    id,
    code,
    severity: 'Warning',
    component: 'PickArm',
    message: `${code} message ${id}`,
    raisedAtSimTime: 40 + id,
    active: true,
    ...overrides,
  }
}

const summary = (alarms: AlarmView[]) =>
  groupAlarms(alarms).map((g) => [g.code, g.component, g.severity, g.occurrences.length])

describe('groupAlarms', () => {
  it('keeps a single alarm as one group of one', () => {
    expect(summary([alarm('VAC_LOW')])).toEqual([['VAC_LOW', 'PickArm', 'Warning', 1]])
    expect(groupAlarms([])).toEqual([])
  })

  it('merges repeats, also when other alarms lie between them, and keeps the first-seen order', () => {
    expect(
      summary([alarm('PICK_FAIL'), alarm('VAC_LOW'), alarm('PICK_FAIL'), alarm('PICK_FAIL_REPEAT')]),
    ).toEqual([
      ['PICK_FAIL', 'PickArm', 'Warning', 2],
      ['VAC_LOW', 'PickArm', 'Warning', 1],
      ['PICK_FAIL_REPEAT', 'PickArm', 'Warning', 1],
    ])
  })

  it('keeps the same code from different components apart and marks it as ambiguous', () => {
    const groups = groupAlarms([
      alarm('TEMP_HIGH', { component: 'GantryAxis' }),
      alarm('TEMP_HIGH', { component: 'TestSocket' }),
      alarm('VAC_LOW'),
    ])
    expect(groups.map((g) => [g.component, g.occurrences.length, g.ambiguous])).toEqual([
      ['GantryAxis', 1, true],
      ['TestSocket', 1, true],
      ['PickArm', 1, false],
    ])
  })

  it('never hides a fault inside a group of warnings', () => {
    expect(summary([alarm('VAC_LOW'), alarm('VAC_LOW', { severity: 'Fault' })])).toEqual([
      ['VAC_LOW', 'PickArm', 'Warning', 1],
      ['VAC_LOW', 'PickArm', 'Fault', 1],
    ])
  })

  it('keeps every original occurrence and does not change its input', () => {
    const alarms = [alarm('PICK_FAIL'), alarm('VAC_LOW'), alarm('PICK_FAIL', { active: false })]
    const before = structuredClone(alarms)
    const groups = groupAlarms(alarms)
    expect(alarms).toEqual(before)
    expect(groups.flatMap((g) => g.occurrences)).toHaveLength(alarms.length)
    expect(groups[0].occurrences).toEqual([before[0], before[2]])
  })
})

describe('relevant alarms in the report', () => {
  const show = (relevantAlarms: AlarmView[]) => {
    const stored = makeInvestigation().report!
    render(<ReportView stored={{ ...stored, report: { ...stored.report, relevantAlarms } }} />)
    return within(screen.getByTestId('report-alarms')).getAllByRole('listitem')
  }

  it('shows no count and no occurrence list when nothing repeats', () => {
    const chips = show([alarm('VAC_LOW'), alarm('VAC_LEAK', { severity: 'Fault' })])
    expect(chips.map((c) => c.textContent)).toEqual(['VAC_LOW', 'VAC_LEAK'])
    expect(chips[0]).toHaveClass('chip-warn')
    expect(chips[1]).toHaveClass('chip-fault')
    expect(screen.queryByTestId('report-alarm-occurrences')).not.toBeInTheDocument()
  })

  it('shows one chip with a count, and every occurrence with its own time and message', () => {
    const chips = show([
      alarm('PICK_FAIL', { message: 'Pick failure at tray', raisedAtSimTime: 61.2 }),
      alarm('VAC_LOW'),
      alarm('PICK_FAIL', { message: 'Pick failure at socket', raisedAtSimTime: 73.9 }),
    ])
    expect(chips).toHaveLength(2)
    expect(chips[0]).toHaveTextContent('PICK_FAIL ×2')
    expect(chips[0]).toHaveAttribute('title', expect.stringContaining('Pick failure at socket'))
    expect(chips[1].textContent).toBe('VAC_LOW')

    const rows = within(screen.getByTestId('report-alarm-occurrences')).getAllByRole('listitem', {
      hidden: true,
    })
    expect(rows).toHaveLength(3)
    expect(rows[0]).toHaveTextContent('61.2 s · Pick failure at tray')
    expect(rows[2]).toHaveTextContent('73.9 s · Pick failure at socket')
  })

  it('names the component only when the code alone would be ambiguous', () => {
    const chips = show([
      alarm('TEMP_HIGH', { component: 'PickArm' }),
      alarm('TEMP_HIGH', { component: 'TestSocket' }),
      alarm('VAC_LOW'),
    ])
    expect(chips[0]).toHaveTextContent('TEMP_HIGH · Pick-and-place arm')
    expect(chips[1]).toHaveTextContent(/^TEMP_HIGH · .*socket/i)
    expect(chips[2].textContent).toBe('VAC_LOW')
  })
})
