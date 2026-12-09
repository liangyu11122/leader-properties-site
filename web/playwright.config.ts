import { defineConfig, devices } from '@playwright/test'

// Everything runs on its own ports against a throw-away API (see e2e/start-api.mjs); the dev site on :5173/:5274 is never used.
const API = 'http://localhost:5290'
const WEB = 'http://localhost:5291'

export default defineConfig({
  testDir: './e2e',
  timeout: 60_000,
  expect: { timeout: 10_000 },
  fullyParallel: true,
  workers: process.env.CI ? 2 : 4,
  retries: 0,
  reporter: [['list']],
  globalSetup: './e2e/global-setup.ts',
  use: { baseURL: WEB, trace: 'retain-on-failure', serviceWorkers: 'block' },
  webServer: [
    { command: 'node e2e/start-api.mjs', url: `${API}/api/site`, timeout: 240_000, reuseExistingServer: false, stdout: 'ignore', stderr: 'pipe' },
    {
      command: 'npx vite --port 5291 --strictPort --bypass-lock',
      url: WEB, timeout: 60_000, reuseExistingServer: false,
      env: { VITE_API_TARGET: API },
    },
  ],
  projects: [
    { name: 'chromium', use: { ...devices['Desktop Chrome'] } },
    { name: 'firefox', use: { ...devices['Desktop Firefox'] } },
    { name: 'webkit', use: { ...devices['Desktop Safari'] } },
  ],
})
