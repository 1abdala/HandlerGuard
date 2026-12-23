import { defineConfig } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { tmpdir } from 'node:os'

const PORT = Number(process.env.E2E_PORT ?? 5090)
/** A second backend with the monitoring agent on; the other tests drive the diagnosis by hand and need it off. */
const AGENT_PORT = PORT + 1
// Config is evaluated again inside every worker process, so the directory is fixed once via the environment
// (inherited by workers). Deleting it here would remove the database from under the running server.
process.env.E2E_DB_DIR ??= join(tmpdir(), `handlerguard-e2e-${Date.now()}`)
const dbDir = process.env.E2E_DB_DIR
mkdirSync(dbDir, { recursive: true })
const OUT = '../artifacts/test-output'

const server = (port: number, monitor: boolean) => ({
  command: 'dotnet run --project ../backend/HandlerGuard.Api -c Debug --no-build',
  url: `http://localhost:${port}/api/health`,
  reuseExistingServer: false,
  timeout: 120_000,
  env: {
    HANDLERGUARD_Urls: `http://localhost:${port}`,
    HANDLERGUARD_ConnectionStrings__HandlerGuard: `Data Source=${join(dbDir, `e2e-${port}.db`)}`,
    HANDLERGUARD_Frontend__DistPath: '../../frontend/dist',
    HANDLERGUARD_Monitor__Enabled: String(monitor),
    // The developer's own mail and model settings must never be used by a test.
    HANDLERGUARD_Email__Host: '',
    HANDLERGUARD_Llm__Endpoint: '',
    DOTNET_ENVIRONMENT: 'Production',
  },
})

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
    viewport: { width: 1600, height: 900 },
    trace: 'retain-on-failure',
    launchOptions: {
      args: ['--use-gl=swiftshader', '--enable-unsafe-swiftshader', '--ignore-gpu-blocklist'],
    },
  },
  projects: [
    {
      name: 'manual',
      testIgnore: /incidents\.spec/,
      use: { baseURL: `http://localhost:${PORT}` },
    },
    {
      name: 'agent',
      testMatch: /incidents\.spec/,
      use: { baseURL: `http://localhost:${AGENT_PORT}` },
    },
  ],
  webServer: [server(PORT, false), server(AGENT_PORT, true)],
})
