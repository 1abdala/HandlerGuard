import { expect, test } from '@playwright/test'
import { SHOTS, openApp, resetBackend, trackErrors, waitForState } from './helpers'

/** The monitoring agent without a model or email: it notices the fault by itself, and a person still decides. */
test('the monitor opens one incident, prepares a proposal and closes it after an approved recovery', async ({
  page,
  request,
}) => {
  const errors = trackErrors(page)
  await resetBackend(request)
  await openApp(page)
  await request.post('/api/simulation/speed', { data: { multiplier: 8 } })
  await page.getByRole('button', { name: /Start simulation/ }).click()
  await page.getByTestId('tab-incidents').click()
  await expect(page.getByTestId('monitor-status')).toContainText('Watching the machine')
  await expect(page.getByTestId('incidents-empty')).toBeVisible()

  await page.getByLabel('Fault scenario').selectOption('AxisDrift')
  await page.getByRole('button', { name: /Inject fault/ }).click()
  await waitForState(page, 'Faulted')

  // Nobody pressed "Run diagnosis".
  await page.getByTestId('tab-incidents').click()
  const incident = page.getByTestId('incident')
  await expect(incident).toHaveCount(1)
  await expect(page.getByTestId('incident-rules')).toContainText('Axis positioning drift')
  await expect(page.getByTestId('incident-rules')).toContainText('Recalibrate axis')
  await expect(page.getByTestId('incident-model')).toContainText('No language model is configured')
  await expect(page.getByTestId('incident-comparison')).toHaveText('Rules only')
  await expect(page.getByTestId('incident-email').first()).toContainText('email is not set up')
  await page.screenshot({ path: `${SHOTS}/e2e-5-incident.png` })
  expect((await (await request.get('/api/machine/snapshot')).json()).state).toBe('Faulted')

  await page.getByTestId('incident-open-proposal').click()
  await page.getByTestId('operator-name').fill('e2e')
  await page.getByTestId('approve-btn').click()
  await page.getByTestId('tab-incidents').click()
  await expect(page.getByTestId('incident-status')).toHaveText('Closed', { timeout: 60_000 })
  await expect(incident).toContainText('Recovery completed')
  await expect(incident).toHaveCount(1)
  expect(errors).toEqual([])
})
