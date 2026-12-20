import { expect, test, type APIRequestContext, type Page } from '@playwright/test'
import { openApp, resetBackend, waitForState } from './helpers'

/** Width of the evidence list → whether source and description sit side by side or stack. */
const WIDTHS = [
  { width: 248, columns: 1 }, // what is left of a 320 px wide panel
  { width: 303, columns: 2 }, // 375 px
  { width: 318, columns: 2 }, // 390 px
  { width: 348, columns: 2 }, // narrowest side panel of the real app
  { width: 696, columns: 2 },
]

const NEUTRAL = 'rgb(36, 50, 69)' // --line
const AMBER = 'rgb(255, 176, 32)' // --warn
const RED = 'rgb(255, 77, 79)' // --fault

async function diagnoseVacuumLeak(page: Page, request: APIRequestContext) {
  await resetBackend(request)
  await openApp(page)
  await request.post('/api/simulation/speed', { data: { multiplier: 8 } })
  await page.getByRole('button', { name: /Start simulation/ }).click()
  await page.getByLabel('Fault scenario').selectOption('VacuumLeak')
  await page.getByRole('button', { name: /Inject fault/ }).click()
  await waitForState(page, 'Faulted')
  await page.getByTestId('run-diagnosis').click()
  const evidence = page.getByTestId('report-evidence')
  await expect(evidence).toBeVisible({ timeout: 60_000 })
  return evidence
}

test('supporting evidence: source and description never overlap, whatever the panel width', async ({
  page,
  request,
}) => {
  const evidence = await diagnoseVacuumLeak(page, request)

  for (const longName of [false, true]) {
    if (longName)
      await evidence
        .locator('.ev-src')
        .first()
        .evaluate((el) => (el.textContent = 'CompareTelemetryWithCommissioningBaseline'))

    for (const { width, columns } of WIDTHS) {
      const rows = await evidence.evaluate((ul, w) => {
        ul.style.width = `${w}px`
        const textBox = (el: Element) => {
          const range = document.createRange()
          range.selectNodeContents(el)
          const { left, right, top, bottom } = range.getBoundingClientRect()
          return { left, right, top, bottom }
        }
        return Array.from(ul.children, (li) => {
          const { right, top, bottom } = li.getBoundingClientRect()
          return {
            row: { right, top, bottom },
            source: textBox(li.querySelector('.ev-src')!),
            text: textBox(li.querySelector('.ev-text')!),
          }
        })
      }, width)

      expect(rows.length).toBeGreaterThan(0)
      rows.forEach(({ row, source, text }, i) => {
        const at = `list ${width}px, row ${i}, long name: ${longName}`
        if (columns === 2) {
          expect(text.left, at).toBeGreaterThanOrEqual(source.right + 8)
          expect(Math.abs(text.top - source.top), at).toBeLessThan(4)
        } else {
          expect(text.top, at).toBeGreaterThanOrEqual(source.bottom)
          expect(text.left, at).toBeCloseTo(source.left, 0)
        }
        expect(Math.max(source.right, text.right), at).toBeLessThanOrEqual(row.right + 0.5)
        expect(Math.max(source.bottom, text.bottom), at).toBeLessThanOrEqual(row.bottom)
        if (i > 0) expect(row.top, at).toBeGreaterThanOrEqual(rows[i - 1].row.bottom)
      })
    }
  }
})

test('evidence severity: neutral, amber and red left borders in both lists, also on wrapped rows', async ({
  page,
  request,
}) => {
  await diagnoseVacuumLeak(page, request)

  // One real report rarely holds every severity in both lists, so the stored one is reloaded with that mix.
  await page.route('**/api/diagnostics/investigations/latest', async (route) => {
    const response = await route.fetch()
    const investigation = await response.json()
    const observation =
      'Hold vacuum: recent 39.78 kPa vs baseline 70 kPa, a long reading that has to wrap. '.repeat(3)
    investigation.report.report.evidence = ['supports', 'ruled_out'].flatMap((supports) =>
      ['Info', 'Warning', 'Fault'].flatMap((severity) =>
        ['Short reading.', observation].map((text) => ({
          source: 'CompareWithBaseline',
          metric: 'vacuum_hold_kpa',
          observation: text,
          value: 39.78,
          baseline: 70,
          severity,
          supports,
        })),
      ),
    )
    await route.fulfill({ response, json: investigation })
  })
  await page.reload()
  await page.getByTestId('tab-diagnosis').click()
  await page.getByText(/Ruled out \/ context/).click()

  for (const testId of ['report-evidence', 'report-context']) {
    const list = page.getByTestId(testId)
    await expect(list).toBeVisible()
    for (const width of [248, 348]) {
      const rows = await list.evaluate((ul, w) => {
        ul.style.width = `${w}px`
        return Array.from(ul.children, (li) => {
          const { borderLeftColor, borderLeftWidth, borderLeftStyle } = getComputedStyle(li)
          return {
            border: `${borderLeftWidth} ${borderLeftStyle} ${borderLeftColor}`,
            height: li.getBoundingClientRect().height,
          }
        })
      }, width)
      const colours = [NEUTRAL, NEUTRAL, AMBER, AMBER, RED, RED]
      expect(
        rows.map((r) => r.border),
        `${testId} at ${width}px`,
      ).toEqual(colours.map((c) => `2px solid ${c}`))
      // The long rows really did wrap, so the colour was checked on multi-line rows too.
      for (const i of [1, 3, 5]) expect(rows[i].height).toBeGreaterThan(rows[i - 1].height + 30)
    }
  }

  // The event log keeps its own three-column row and has no severity border.
  await page.getByRole('tab', { name: 'Events' }).click()
  const event = page.getByTestId('event-log').locator('.ev').first()
  await expect(event).toHaveCSS('grid-template-columns', /^58px 120px /)
  await expect(event).toHaveCSS('border-left-width', '0px')
})
