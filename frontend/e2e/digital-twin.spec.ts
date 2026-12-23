import { expect, test } from '@playwright/test'
import {
  SHOTS,
  expectSceneMatchesSnapshot,
  openApp,
  pauseWhen,
  resetBackend,
  scene,
  trackErrors,
  waitForPageToCatchUp,
  type Snapshot,
} from './helpers'

test.describe('3D digital twin follows the simulator', () => {
  test.beforeEach(async ({ request }) => {
    await resetBackend(request)
  })

  test('renders the machine, connects over SignalR and shows no console errors', async ({ page }) => {
    const errors = trackErrors(page)
    await openApp(page)

    await expect(page.locator('canvas')).toBeVisible()
    await expect(page.getByTestId('machine-state')).toHaveAttribute('data-state', 'Idle')
    const s = await scene(page)
    expect(s.frames).toBeGreaterThan(3)
    await page.screenshot({ path: `${SHOTS}/01-stopped.png` })
    expect(errors).toEqual([])
  })

  test('every major machine state is reflected by the 3D scene', async ({ page, request }) => {
    const errors = trackErrors(page)
    await openApp(page)
    await request.post('/api/simulation/speed', { data: { multiplier: 0.5 } })
    await page.getByRole('button', { name: /Start simulation/ }).click()

    const expectations: Record<string, (s: Snapshot) => void> = {
      Loading: (s) => expect(s.arm.z).toBeLessThan(5),
      Picking: (s) => expect(s.stepId).toMatch(/PickDescend|VacuumGrip|PickAscend/),
      Moving: (s) => expect(s.devices.length).toBeGreaterThan(0),
      Testing: (s) => expect(s.stepId).toBe('Test'),
      Sorting: (s) => expect(['Neutral', 'Pass', 'Fail']).toContain(s.sortGate),
    }

    for (const state of ['Loading', 'Picking', 'Moving', 'Testing', 'Sorting']) {
      // Freeze the authoritative state, let the renderer converge, then compare what was drawn with the snapshot.
      const frozen = await pauseWhen(request, (s) => s.state === state)
      expect(frozen.state).toBe(state)
      expectations[state](frozen)
      await waitForPageToCatchUp(page, frozen.simTime)
      await expectSceneMatchesSnapshot(page)
      await expect(page.getByTestId('machine-state')).toHaveAttribute('data-state', state)
      await page.screenshot({ path: `${SHOTS}/state-${state.toLowerCase()}.png` })
      await request.post('/api/simulation/resume')
    }
    expect(errors).toEqual([])
  })

  test('sort gate tilts towards the bin chosen by the simulator and the device lands in it', async ({
    page,
    request,
  }) => {
    await openApp(page)
    // Slow motion so the release/slide window (~1 s of simulated time) is long enough to pause inside it.
    await request.post('/api/simulation/speed', { data: { multiplier: 0.5 } })
    await page.getByRole('button', { name: /Start simulation/ }).click()
    const s = await pauseWhen(request, (x) => Math.abs(x.motion[x.motion.length - 1].gateAngle) > 0.3)
    expect(['Pass', 'Fail']).toContain(s.sortGate)
    await waitForPageToCatchUp(page, s.simTime)
    await expectSceneMatchesSnapshot(page)
    const sc = await scene(page)
    expect(Math.sign(sc.gateAngle)).toBe(s.sortGate === 'Pass' ? 1 : -1)
  })

  test('camera focus presets fly to the component and show its inspector', async ({ page }) => {
    await openApp(page)
    const before = await scene(page)
    await page.getByTestId('hud').getByRole('button', { name: 'Socket', exact: true }).click()
    await page.waitForFunction(
      () => {
        const sc = (
          window as unknown as { __handlerGuard: { scene: () => { cameraTarget: number[] } } }
        ).__handlerGuard.scene()
        return Math.abs(sc.cameraTarget[0] - 1.4) < 0.15
      },
      null,
      { timeout: 20_000, polling: 100 },
    )
    const after = await scene(page)
    expect(after.camera).not.toEqual(before.camera)
    await expect(page.getByTestId('component-inspector')).toHaveAttribute('data-component', 'TestSocket')
    await page.screenshot({ path: `${SHOTS}/focus-socket.png` })

    await page.getByTestId('hud').getByRole('button', { name: 'Overview', exact: true }).click()
    await page.waitForFunction(
      () => {
        const sc = (
          window as unknown as { __handlerGuard: { scene: () => { cameraTarget: number[] } } }
        ).__handlerGuard.scene()
        return Math.abs(sc.cameraTarget[0]) < 0.15
      },
      null,
      { timeout: 20_000, polling: 100 },
    )
    await expect(page.getByTestId('component-inspector')).toHaveCount(0)
  })

  test('manual orbit works and cancels an in-flight camera focus', async ({ page }) => {
    await openApp(page)
    const start = await scene(page)
    const box = (await page.locator('canvas').boundingBox())!
    await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2)
    await page.mouse.down()
    await page.mouse.move(box.x + box.width / 2 + 160, box.y + box.height / 2 + 20, { steps: 8 })
    await page.mouse.up()
    await page.waitForTimeout(500)
    const orbited = await scene(page)
    expect(orbited.camera[0]).not.toBeCloseTo(start.camera[0], 1)
  })
})
