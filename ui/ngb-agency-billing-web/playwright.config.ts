import path from 'node:path'
import { fileURLToPath } from 'node:url'

import { defineConfig, devices } from '@playwright/test'

import { AGENCY_BILLING_WEB_DEV_HOST, AGENCY_BILLING_WEB_DEV_PORT } from './devServer.config'
import { firefoxConnection, loadE2eEnv, resolvePlaywrightAuthFile } from '../tests/e2e/support/e2eEnv'

const uiWorkspaceDir = fileURLToPath(new URL('..', import.meta.url))
const e2eHost = process.env.AGENCY_BILLING_WEB_E2E_HOST?.trim() || AGENCY_BILLING_WEB_DEV_HOST
// Keep E2E servers outside the adjacent ports used by running vertical dev servers.
const e2ePort = parsePort(process.env.AGENCY_BILLING_WEB_E2E_PORT, AGENCY_BILLING_WEB_DEV_PORT + 100)
const e2eBaseUrl = `http://${e2eHost}:${e2ePort}`
const workCenterSpecs = /agency-billing-web\/work-center\.spec\.ts/

loadE2eEnv({
  rootDir: uiWorkspaceDir,
  appDirectory: 'ngb-agency-billing-web',
})

function parsePort(value: string | undefined, fallback: number): number {
  const parsed = Number.parseInt(String(value ?? '').trim(), 10)
  return Number.isFinite(parsed) && parsed > 0 ? parsed : fallback
}

export default defineConfig({
  testDir: '../tests/e2e',
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 2 : 0,
  workers: process.env.CI ? 2 : undefined,
  reporter: [['list'], ['html', { open: 'never' }]],
  use: {
    baseURL: e2eBaseUrl,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'retain-on-failure',
  },
  webServer: {
    command: `npm --workspace ngb-agency-billing-web run dev -- --host ${e2eHost} --port ${e2ePort} --strictPort --mode e2e`,
    port: e2ePort,
    reuseExistingServer: false,
    cwd: path.resolve(uiWorkspaceDir),
  },
  projects: [
    {
      name: 'setup-chromium',
      testMatch: /auth\.setup\.ts/,
      use: {
        ...devices['Desktop Chrome'],
      },
    },
    {
      name: 'setup-firefox',
      testMatch: /auth\.setup\.ts/,
      use: { ...devices['Desktop Firefox'], ...firefoxConnection() },
    },
    {
      name: 'setup-webkit',
      testMatch: /auth\.setup\.ts/,
      use: { ...devices['Desktop Safari'] },
    },
    {
      name: 'desktop-standard',
      dependencies: ['setup-chromium'],
      testMatch: /agency-billing-web\/.*\.spec\.ts/,
      use: {
        storageState: resolvePlaywrightAuthFile(uiWorkspaceDir, 'chromium'),
        ...devices['Desktop Chrome'],
        viewport: { width: 1440, height: 900 },
      },
    },
    {
      name: 'mobile-work-center',
      dependencies: ['setup-webkit'],
      testMatch: workCenterSpecs,
      use: {
        storageState: resolvePlaywrightAuthFile(uiWorkspaceDir, 'webkit'),
        ...devices['iPhone 13'],
      },
    },
    {
      name: 'firefox-work-center',
      dependencies: ['setup-firefox'],
      testMatch: workCenterSpecs,
      use: {
        storageState: resolvePlaywrightAuthFile(uiWorkspaceDir, 'firefox'),
        ...devices['Desktop Firefox'],
        ...firefoxConnection(),
      },
    },
    {
      name: 'webkit-work-center',
      dependencies: ['setup-webkit'],
      testMatch: workCenterSpecs,
      use: {
        storageState: resolvePlaywrightAuthFile(uiWorkspaceDir, 'webkit'),
        ...devices['Desktop Safari'],
      },
    },
  ],
})
