import { defineConfig, devices } from "@playwright/test"

/*
 * Takes the screenshots in docs/images, which the README shows. It walks a fresh
 * installation through setup on the demo fleet, so every name in a picture is
 * invented, and nothing reaches Microsoft.
 *
 *   npm run dev:db
 *   npm run screenshots --workspace @pbi-ops/web
 *
 * It uses its own database and ports, so a development installation is never touched.
 */
const WEB_PORT = process.env.PBIOPS_SHOTS_WEB_PORT ?? "5186"
const SERVER = `http://localhost:${process.env.PBIOPS_SHOTS_SERVER_PORT ?? "5086"}`
const WEB = `http://localhost:${WEB_PORT}`

export const SETUP_CODE = "SHOTS-CODE"

export default defineConfig({
  testDir: ".",
  fullyParallel: false,
  workers: 1,
  timeout: 180_000,
  reporter: "list",
  use: {
    ...devices["Desktop Chrome"],
    baseURL: WEB,
    viewport: { width: 1440, height: 900 },
    deviceScaleFactor: 2,
    reducedMotion: "reduce",
  },
  webServer: [
    {
      command: "node e2e/start-server.mjs",
      cwd: "..",
      url: `${SERVER}/api/status`,
      env: {
        PBIOPS_E2E_SERVER_URL: SERVER,
        PBIOPS_E2E_SETUP_CODE: SETUP_CODE,
        PBIOPS_E2E_DATABASE: process.env.PBIOPS_SHOTS_DATABASE ?? "pbiops_screenshots",
      },
      reuseExistingServer: false,
      timeout: 180_000,
      stdout: "pipe",
    },
    {
      command: `npx vite --port ${WEB_PORT} --strictPort`,
      cwd: "..",
      url: WEB,
      env: { PBIOPS_SERVER_URL: SERVER },
      reuseExistingServer: false,
      timeout: 60_000,
    },
  ],
})
