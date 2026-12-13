import { expect, test, type APIRequestContext } from '@playwright/test'
import { SHOTS, openApp, resetBackend, scene, snapshot, trackErrors, waitForState } from './helpers'

/** Components whose 3D assembly carries an alarm tag (the label shown in the scene for each). */
const TAGGED: Record<string, string> = {
  PickArm: 'Pick-and-place arm',
  PositioningStage: 'Positioning stage',
  VisionCamera: 'Vision camera',
}

const SCENARIOS = [
  { fault: 'VacuumLeak', rootCause: 'vacuum_leak_pick_arm', action: 'ReplaceVacuumCup' },
  { fault: 'AxisDrift', rootCause: 'axis_positioning_drift', action: 'RecalibrateAxis' },
  { fault: 'VisionTimeout', rootCause: null, action: null },
] as const

async function diagnoseAndApprove(request: APIRequestContext): Promise<string> {
  const run = await (await request.post('/api/diagnostics/run', { data: { operator: 'e2e' } })).json()
  let inv = run
  for (let i = 0; i < 120 && inv.status === 'Running'; i++) {
    await new Promise((r) => setTimeout(r, 500))
    inv = await (await request.get(`/api/diagnostics/investigations/${run.id}`)).json()
  }
  expect(inv.status).toBe('Completed')
  expect(inv.proposal?.proposalId, 'the diagnosis should propose a recovery').toBeTruthy()
  const id = Number(inv.proposal.proposalId)
  const proposal = await (await request.get(`/api/recovery/proposals/${id}`)).json()
  const res = await request.post(`/api/recovery/proposals/${id}/approve`, {
    data: { action: proposal.action, operator: 'e2e' },
  })
  expect(res.ok()).toBeTruthy()
  return proposal.action as string
}

test.describe('3D scene during every fault scenario', () => {
  for (const sc of SCENARIOS) {
    test(`${sc.fault}: the fault shows on the right assembly and the signal tower, and clears after an approved recovery`, async ({
      page,
      request,
    }) => {
      const errors = trackErrors(page)
      await resetBackend(request)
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
      // normal operation: signal tower green, no alarm tag anywhere
      await expect.poll(async () => (await scene(page)).signal, { timeout: 30_000 }).toBe('green')
      await expect(page.locator('.scene-tag')).toHaveCount(0)

      await page.getByLabel('Fault scenario').selectOption(sc.fault)
      await page.getByRole('button', { name: /Inject fault/ }).click()
      await waitForState(page, 'Faulted')

      // the tower turns red and every faulted component with a tagged assembly is named in the scene
      await expect.poll(async () => (await scene(page)).signal, { timeout: 30_000 }).toBe('red')
      const snap = (await snapshot(page))!
      const faulted = snap.components.filter((c) => c.status !== 'Normal').map((c) => c.id)
      expect(faulted.length).toBeGreaterThan(0)
      for (const id of faulted.filter((f) => f in TAGGED)) {
        await expect(page.locator('.scene-tag', { hasText: TAGGED[id] })).toBeVisible()
      }
      // a tag always carries the alarm code the backend raised
      const codes = snap.activeAlarms.map((a) => a.code)
      const tagTexts = await page.locator('.scene-tag').allInnerTexts()
      for (const t of tagTexts)
        expect(
          codes.some((c) => t.includes(c)),
          t,
        ).toBeTruthy()
      await page.screenshot({ path: `${SHOTS}/scene-${sc.fault.toLowerCase()}-faulted.png` })

      // diagnose and approve through the API (the UI path is covered in fault-recovery.spec.ts)
      const action = await diagnoseAndApprove(request)
      if (sc.action) expect(action).toBe(sc.action)
      await page.waitForFunction(
        () => {
          const s = (
            window as unknown as {
              __handlerGuard: { snapshot: () => { state: string; activeAlarms: unknown[] } }
            }
          ).__handlerGuard.snapshot()
          return !!s && s.state !== 'Faulted' && s.state !== 'Recovering' && s.activeAlarms.length === 0
        },
        null,
        { timeout: 90_000, polling: 200 },
      )
      await expect(page.locator('.scene-tag')).toHaveCount(0, { timeout: 30_000 })
      await expect.poll(async () => (await scene(page)).signal, { timeout: 30_000 }).not.toBe('red')
      await page.screenshot({ path: `${SHOTS}/scene-${sc.fault.toLowerCase()}-recovered.png` })
      expect(errors).toEqual([])
    })
  }
})
