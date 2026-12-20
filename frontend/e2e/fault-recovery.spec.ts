import { expect, test } from '@playwright/test'
import { SHOTS, openApp, resetBackend, snapshot, trackErrors, waitForState } from './helpers'

/** Full operator workflow against the real backend: fault → diagnosis → reject → diagnosis → approve → recovery → history. */
test.describe('fault diagnosis and approved recovery', () => {
  test.beforeEach(async ({ request }) => {
    await resetBackend(request)
  })

  test('vacuum leak: diagnose, reject, diagnose again, approve, machine recovers and history records it', async ({
    page,
    request,
  }) => {
    const errors = trackErrors(page)
    await openApp(page)
    await request.post('/api/simulation/speed', { data: { multiplier: 8 } })

    // 1-2. start the simulation
    await page.getByRole('button', { name: /Start simulation/ }).click()
    await page.waitForFunction(
      () =>
        ((
          window as unknown as { __handlerGuard: { snapshot: () => { simTime: number } } }
        ).__handlerGuard.snapshot()?.simTime ?? 0) > 12,
      null,
      { timeout: 60_000 },
    )

    // 3. inject a vacuum leak from the fault bench
    await page.getByLabel('Fault scenario').selectOption('VacuumLeak')
    await page.getByRole('button', { name: /Inject fault/ }).click()

    // 4. the machine faults and the pick arm is highlighted as faulty
    await waitForState(page, 'Faulted')
    const faulted = await snapshot(page)
    expect(faulted.components.find((c) => c.id === 'PickArm')?.status).toBe('Fault')
    expect(faulted.activeAlarms.some((a) => a.severity === 'Fault')).toBeTruthy()
    await expect(page.getByTestId('machine-state')).toHaveAttribute('data-state', 'Faulted')
    // The diagnosis tab comes forward by itself when the machine faults.
    await expect(page.getByTestId('diagnosis-panel')).toBeVisible()
    await page.screenshot({ path: `${SHOTS}/e2e-1-faulted.png` })

    // 5-6. run the diagnosis and review the agent's tool activity and explanation
    await page.getByTestId('run-diagnosis').click()
    await expect(page.getByTestId('diagnostic-report')).toBeVisible({ timeout: 60_000 })
    await expect(page.getByTestId('diagnostic-report')).toHaveAttribute(
      'data-root-cause',
      'vacuum_leak_pick_arm',
    )
    await expect(page.getByTestId('report-verdict')).toHaveText('Fault identified')
    await expect(page.getByTestId('report-evidence')).toContainText('kPa')
    await expect(page.getByTestId('report-alarms')).toContainText('VAC')
    // Repeated alarms share a chip, but the counts add up to every occurrence the stored report holds.
    const stored = await (await request.get('/api/diagnostics/investigations/latest')).json()
    const counts = await page
      .getByTestId('report-alarms')
      .locator('li')
      .evaluateAll((chips) => chips.map((c) => Number(c.getAttribute('data-count'))))
    expect(counts.reduce((sum, n) => sum + n, 0)).toBe(stored.report.report.relevantAlarms.length)
    await expect(page.getByTestId('report-explanation')).not.toBeEmpty()
    const toolSteps = page.locator('[data-testid="agent-step"][data-kind="tool"]')
    expect(await toolSteps.count()).toBeGreaterThanOrEqual(6)
    await expect(page.getByTestId('agent-timeline')).toContainText('QueryTelemetry')
    await expect(page.getByTestId('proposal-action')).toHaveText('Replace vacuum cup')
    await expect(page.getByTestId('proposal-status')).toHaveText('Awaiting your decision')
    await page.screenshot({ path: `${SHOTS}/e2e-2-diagnosis.png`, fullPage: false })

    // 7. reject: nothing runs, the machine stays faulted. Decisions need a typed operator name.
    await expect(page.getByTestId('approve-btn')).toBeDisabled()
    await page.getByTestId('operator-name').fill('e2e-operator')
    await page.getByLabel('Decision note').fill('Technician must inspect first')
    await page.getByTestId('reject-btn').click()
    await expect(page.locator('[data-testid="proposal-card"][data-status="Rejected"]')).toHaveCount(1)
    await page.waitForTimeout(1500)
    expect((await snapshot(page)).state).toBe('Faulted')

    // 8. diagnose again and approve this time
    await page.getByTestId('run-diagnosis').click()
    const pending = page.locator('[data-testid="proposal-card"][data-status="Pending"]')
    await expect(pending).toHaveCount(1, { timeout: 60_000 })
    await pending.getByTestId('approve-btn').click()

    // 9. the simulator runs the recovery and returns to normal operation
    await expect(page.locator('[data-testid="proposal-card"][data-status="Succeeded"]')).toHaveCount(1, {
      timeout: 60_000,
    })
    await page.waitForFunction(
      () => {
        const s = (
          window as unknown as {
            __handlerGuard: { snapshot: () => { state: string; activeAlarms: unknown[] } }
          }
        ).__handlerGuard.snapshot()
        return s.state !== 'Faulted' && s.state !== 'Recovering' && s.activeAlarms.length === 0
      },
      null,
      { timeout: 60_000 },
    )
    const recovered = await snapshot(page)
    expect(recovered.components.every((c) => c.status === 'Normal')).toBeTruthy()
    await page.screenshot({ path: `${SHOTS}/e2e-3-recovered.png` })

    // 10. history shows the fault, its report, the rejected and the approved proposal
    await page.getByTestId('tab-history').click()
    const fault = page.getByTestId('history-fault')
    await expect(fault).toHaveCount(1)
    await expect(fault).toHaveAttribute('data-status', 'Resolved')
    await expect(fault).toContainText('VacuumLeak')
    expect(await fault.getByTestId('history-report').count()).toBeGreaterThanOrEqual(2)
    await expect(fault.locator('[data-testid="proposal-card"][data-status="Rejected"]')).toHaveCount(1)
    await expect(fault.locator('[data-testid="proposal-card"][data-status="Succeeded"]')).toHaveCount(1)
    await expect(page.getByTestId('audit-list')).toContainText('RecoveryRejected')
    await expect(page.getByTestId('audit-list')).toContainText('RecoveryApproved')
    await expect(page.getByTestId('audit-list')).toContainText('by e2e-operator')
    await expect(page.getByTestId('audit-list')).toContainText('FaultResolved')
    await page.screenshot({ path: `${SHOTS}/e2e-4-history.png` })

    expect(errors).toEqual([])
  })

  test('a failed first recovery is shown, the machine stays faulted and a second approval succeeds', async ({
    page,
    request,
  }) => {
    const errors = trackErrors(page)
    await openApp(page)
    await request.post('/api/simulation/speed', { data: { multiplier: 8 } })
    await page.getByRole('button', { name: /Start simulation/ }).click()
    await page.waitForFunction(
      () =>
        ((
          window as unknown as { __handlerGuard: { snapshot: () => { simTime: number } } }
        ).__handlerGuard.snapshot()?.simTime ?? 0) > 12,
      null,
      { timeout: 60_000 },
    )
    await page.getByLabel('Fault scenario').selectOption('AxisDrift')
    await page.getByLabel(/first recovery fails/).check()
    await page.getByRole('button', { name: /Inject fault/ }).click()
    await waitForState(page, 'Faulted')

    await page.getByTestId('run-diagnosis').click()
    await expect(page.getByTestId('diagnostic-report')).toHaveAttribute(
      'data-root-cause',
      'axis_positioning_drift',
      { timeout: 60_000 },
    )
    await page.getByTestId('operator-name').fill('e2e-operator')
    await page.getByTestId('approve-btn').click()
    await expect(page.locator('[data-testid="proposal-card"][data-status="Failed"]')).toHaveCount(1, {
      timeout: 60_000,
    })
    await waitForState(page, 'Faulted')
    await expect(page.getByText(/Attempt 1: failed/)).toBeVisible()

    await page.getByTestId('run-diagnosis').click()
    const pending = page.locator('[data-testid="proposal-card"][data-status="Pending"]')
    await expect(pending).toHaveCount(1, { timeout: 60_000 })
    await pending.getByTestId('approve-btn').click()
    await expect(page.locator('[data-testid="proposal-card"][data-status="Succeeded"]')).toHaveCount(1, {
      timeout: 60_000,
    })
    expect(errors).toEqual([])
  })

  test('the run-diagnosis control is disabled until the simulation has started', async ({ page }) => {
    await openApp(page)
    await page.getByTestId('tab-diagnosis').click()
    await expect(page.getByTestId('run-diagnosis')).toBeDisabled()
    await expect(page.getByTestId('diagnosis-empty')).toContainText('Start the simulation')
  })
})
