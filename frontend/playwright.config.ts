import { defineConfig } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { tmpdir } from 'node:os'

const PORT = Number(process.env.E2E_PORT ?? 5090)
// Config is evaluated again inside every worker process, so the directory is fixed once via the environment
// (inherited by workers). Deleting it here would remove the database from under the running server.
process.env.E2E_DB_DIR ??= join(tmpdir(), `handlerguard-e2e-${Date.now()}`)
const dbDir = process.env.E2E_DB_DIR
mkdirSync(dbDir, { recursive: true })
const OUT = '../artifacts/test-output'

/**
 * End-to-end tests run against the real backend (serving the built frontend) with a throw-away SQLite file.
 * Build first: `dotnet build backend` and `npm run build` (scripts/test-all does both).
 */
export default defineConfig({
  testDir: './e2e',
  timeout: 180_000,
  expect: { timeout: 20_000 },
  fullyParallel: false,
  workers: 1,
  retries: 0,
  outputDir: `${OUT}/playwright-results`,
  reporter: [['list'], ['html', { open: 'never', outputFolder: `${OUT}/playwright-report` }]],
  use: {
    baseURL: `http://localhost:${PORT}`,
    viewport: { width: 1600, height: 900 },
    trace: 'retain-on-failure',
    launchOptions: {
      args: ['--use-gl=swiftshader', '--enable-unsafe-swiftshader', '--ignore-gpu-blocklist'],
    },
  },
  webServer: {
    command: 'dotnet run --project ../backend/HandlerGuard.Api -c Debug --no-build',
    url: `http://localhost:${PORT}/api/health`,
    reuseExistingServer: false,
    timeout: 120_000,
    env: {
      HANDLERGUARD_Urls: `http://localhost:${PORT}`,
      HANDLERGUARD_ConnectionStrings__HandlerGuard: `Data Source=${join(dbDir, 'e2e.db')}`,
      HANDLERGUARD_Frontend__DistPath: '../../frontend/dist',
      DOTNET_ENVIRONMENT: 'Production',
    },
  },
})
