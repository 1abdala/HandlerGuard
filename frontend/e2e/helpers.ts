import { expect, type Page, type APIRequestContext } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { fileURLToPath } from 'node:url'

/** Never docs/: scripts/generate-docs-artifacts.ps1 is the only thing that publishes screenshots there. */
export const SHOTS = join(
  fileURLToPath(new URL('.', import.meta.url)),
  '..',
  '..',
  'artifacts',
  'test-output',
  'screenshots',
)
mkdirSync(SHOTS, { recursive: true })

/** Collects console errors and uncaught page errors so a test can assert the app ran clean. */
export function trackErrors(page: Page): string[] {
  const errors: string[] = []
  page.on('console', (m) => {
    if (m.type() === 'error') errors.push(`console: ${m.text()}`)
    // A leaked WebGL context is only a *warning* in the browser, but it ends with the 3D scene going blank.
    if (m.type() === 'warning' && /too many active webgl contexts/i.test(m.text()))
      errors.push(`webgl leak: ${m.text()}`)
  })
  page.on('pageerror', (e) => errors.push(`pageerror: ${e.message}`))
  page.on('response', (r) => {
    if (r.status() >= 400) errors.push(`http ${r.status()}: ${r.url()}`)
  })
  page.on('requestfailed', (r) => errors.push(`requestfailed: ${r.url()} ${r.failure()?.errorText}`))
  return errors
}

export async function resetBackend(request: APIRequestContext): Promise<void> {
  const res = await request.post('/api/simulation/reset')
  expect(res.ok()).toBeTruthy()
  await request.post('/api/simulation/speed', { data: { multiplier: 1 } })
}

export async function openApp(page: Page): Promise<void> {
  await page.goto('/')
  await expect(page.getByRole('status', { name: /Connection: Live/ })).toBeVisible()
  await page.waitForFunction(() => (window as unknown as HG).__handlerGuard?.scene().frames > 3)
}

export interface HG {
  __handlerGuard: { snapshot: () => Snapshot | null; scene: () => Scene }
}
export interface Snapshot {
  state: string
  mode: string
  stepId: string
  simTime: number
  arm: { x: number; z: number; vacuumOn: boolean }
  sortGate: string
  contactorEngaged: boolean
  tray: { offsetX: number }
  devices: Array<{ id: string }>
  components: Array<{ id: string; status: string }>
  activeAlarms: Array<{ code: string; severity: string }>
  motion: Array<{ contactorSlide: number; contactorPress: number; gateAngle: number }>
}
export interface Scene {
  frames: number
  armXmm: number
  armZmm: number
  contactorSlide: number
  contactorPress: number
  gateAngle: number
  trayOffsetXmm: number
  signal: 'off' | 'green' | 'amber' | 'red'
  deviceMeshes: number
  camera: [number, number, number]
  cameraTarget: [number, number, number]
}

export const snapshot = (page: Page) =>
  page.evaluate(() => (window as unknown as HG).__handlerGuard.snapshot() as Snapshot)
export const scene = (page: Page) =>
  page.evaluate(() => (window as unknown as HG).__handlerGuard.scene() as Scene)

export async function waitForState(page: Page, state: string, timeout = 90_000): Promise<void> {
  await page.waitForFunction((s) => (window as unknown as HG).__handlerGuard.snapshot()?.state === s, state, {
    timeout,
    polling: 50,
  })
}

/** Waits until the rendered scene has converged on the (paused) authoritative snapshot. */
export async function expectSceneMatchesSnapshot(
  page: Page,
  opts: { armTolMm?: number } = {},
): Promise<void> {
  const tol = opts.armTolMm ?? 6
  await page.waitForFunction(
    (t) => {
      const hg = (window as unknown as HG).__handlerGuard
      const s = hg.snapshot()
      const sc = hg.scene()
      if (!s) return false
      const m = s.motion[s.motion.length - 1]
      return (
        Math.abs(sc.armXmm - s.arm.x) < t &&
        Math.abs(sc.armZmm - s.arm.z) < t &&
        Math.abs(sc.contactorSlide - m.contactorSlide) < 0.02 &&
        Math.abs(sc.contactorPress - m.contactorPress) < 0.02 &&
        Math.abs(sc.gateAngle - m.gateAngle) < 0.02
      )
    },
    tol,
    { timeout: 20_000, polling: 100 },
  )
}

/**
 * Polls the authoritative state over REST (immune to a busy, software-rendered browser tab) and pauses the
 * simulation the moment `predicate` holds. Returns the frozen snapshot.
 */
export async function pauseWhen(
  request: APIRequestContext,
  predicate: (s: Snapshot) => boolean,
  timeoutMs = 120_000,
): Promise<Snapshot> {
  const deadline = Date.now() + timeoutMs
  while (Date.now() < deadline) {
    const s = (await (await request.get('/api/machine/snapshot')).json()) as Snapshot
    if (predicate(s)) {
      const paused = await request.post('/api/simulation/pause')
      expect(paused.ok()).toBeTruthy()
      return (await (await request.get('/api/machine/snapshot')).json()) as Snapshot
    }
    await new Promise((r) => setTimeout(r, 25))
  }
  throw new Error('Timed out waiting for the simulator to reach the expected condition')
}

/** Waits until the page has received the same (frozen) simulated time as the server. */
export async function waitForPageToCatchUp(page: Page, simTime: number): Promise<void> {
  await page.waitForFunction(
    (t) => (window as unknown as HG).__handlerGuard.snapshot()?.simTime === t,
    simTime,
    { timeout: 30_000, polling: 100 },
  )
}
