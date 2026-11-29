// Starts the PBI-Ops server for end-to-end tests on a database that is empty every time.
import { execFileSync, spawn } from "node:child_process"
import { mkdtempSync } from "node:fs"
import { tmpdir } from "node:os"
import { join } from "node:path"
import { fileURLToPath } from "node:url"

const root = fileURLToPath(new URL("../../..", import.meta.url))
// Another checkout running these tests at the same time names its own database and ports.
const database = process.env.PBIOPS_E2E_DATABASE ?? "pbiops_e2e"
const password = process.env.PBIOPS_DB_PASSWORD ?? "pbiops-dev-only"

// The server creates the database again when it applies its migrations.
execFileSync(
  "docker",
  ["compose", "exec", "-T", "db", "psql", "-U", "pbiops", "-d", "postgres", "-v", "ON_ERROR_STOP=1",
    "-c", `drop database if exists ${database} with (force)`],
  { cwd: root, stdio: "inherit" }
)

const server = spawn("dotnet", ["run", "--project", "apps/server", "--no-launch-profile"], {
  cwd: root,
  stdio: "inherit",
  env: {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: "Production",
    ASPNETCORE_URLS: process.env.PBIOPS_E2E_SERVER_URL,
    ConnectionStrings__Fleet: `Host=localhost;Port=54329;Database=${database};Username=pbiops;Password=${password}`,
    Setup__Code: process.env.PBIOPS_E2E_SETUP_CODE,
    // Every test signs in, far more often than a person would. The limit itself is covered by server tests.
    Auth__AttemptsPerMinute: "1000",
    // Deliveries are looked for often, so a test does not wait on the sender.
    Webhooks__PollMilliseconds: "200",
    Alerts__PollMilliseconds: "200",
    // The browser tests must never reach Microsoft or use anyone's sign-in: no Azure CLI, and
    // replay mode over an empty folder, which answers nothing and sends nothing.
    PowerBi__AzureCli__Enabled: "false",
    PowerBi__Snapshot__Mode: "Replay",
    PowerBi__Snapshot__Directory: mkdtempSync(join(tmpdir(), "pbiops-e2e-no-snapshots-")),
  },
})

for (const signal of ["SIGINT", "SIGTERM"]) process.on(signal, () => server.kill(signal))
server.on("exit", (code) => process.exit(code ?? 0))
