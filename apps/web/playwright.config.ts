import { defineConfig, devices } from "@playwright/test"

/*
 * End-to-end tests run the real server and the real web app against their own
 * database, on their own ports, so they never touch a development installation.
 * They need the database container: `npm run dev:db`.
 *
 * A second checkout can run them at the same time on other ports and another
 * database: PBIOPS_E2E_SERVER_PORT, PBIOPS_E2E_WEB_PORT, PBIOPS_E2E_DATABASE.
 */
const WEB_PORT = process.env.PBIOPS_E2E_WEB_PORT ?? "5183"
const SERVER = `http://localhost:${process.env.PBIOPS_E2E_SERVER_PORT ?? "5083"}`
const WEB = `http://localhost:${WEB_PORT}`

export const SETUP_CODE = "E2E-CODE"

export default defineConfig({
  testDir: "./e2e",
  // The tests share one installation and walk it from first run onward, so order matters.
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  reporter: process.env.CI ? [["github"], ["list"]] : "list",
  use: {
    baseURL: WEB,
    trace: "retain-on-failure",
  },
  projects: [{ name: "chromium", use: devices["Desktop Chrome"] }],
  webServer: [
    {
      // Drops the end-to-end database, then starts the server on an empty one.
      command: "node e2e/start-server.mjs",
      url: `${SERVER}/api/status`,
      env: { PBIOPS_E2E_SERVER_URL: SERVER, PBIOPS_E2E_SETUP_CODE: SETUP_CODE },
      reuseExistingServer: false,
      timeout: 180_000,
      stdout: "pipe",
    },
    {
      command: `npx vite --port ${WEB_PORT} --strictPort`,
      url: WEB,
      env: { PBIOPS_SERVER_URL: SERVER },
      reuseExistingServer: false,
      timeout: 60_000,
    },
  ],
})
