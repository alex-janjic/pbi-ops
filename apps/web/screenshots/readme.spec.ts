import { mkdirSync } from "node:fs"
import { fileURLToPath } from "node:url"
import { expect, type Page, test } from "@playwright/test"
import { SETUP_CODE } from "./playwright.config"

/*
 * The README's screenshots, taken from a fresh installation on the demo fleet.
 * Each one is taken in the light and the dark theme, as docs/images/<name>-light.png
 * and <name>-dark.png, so the README can show the one that matches the reader's GitHub.
 * The owner account is made up for this database, which is dropped on every run.
 */
const OWNER = { email: "owner@example.com", password: "a long screenshot passphrase" }
const OUT = fileURLToPath(new URL("../../../docs/images/", import.meta.url))

test.describe.configure({ mode: "serial" })

/** Opens the page in each theme with every entrance settled, waits for it to be still, and saves it. */
async function shoot(page: Page, path: string, name: string, ready: (page: Page) => Promise<void>) {
  mkdirSync(OUT, { recursive: true })
  for (const theme of ["light", "dark"] as const) {
    const url = new URL(path, "http://x")
    url.searchParams.set("theme", theme)
    url.searchParams.set("motion", "off")
    await page.goto(url.pathname + url.search)
    await ready(page)
    await page.evaluate(() => document.fonts.ready)
    await page.mouse.move(0, 0)
    await page.waitForTimeout(400)
    await page.screenshot({ path: `${OUT}${name}-${theme}.png` })
  }
}

async function signIn(page: Page) {
  await page.goto("/sign-in?motion=off")
  await page.getByLabel("Email").fill(OWNER.email)
  await page.getByLabel("Password", { exact: true }).fill(OWNER.password)
  await page.getByRole("button", { name: "Sign in" }).click()
  await expect(page.getByRole("button", { name: "Sign out" }).first()).toBeVisible()
}

test("setup, from the owner account to confirmed customers", async ({ page }) => {
  await page.goto("/setup?motion=off")
  await page.getByLabel("Setup code").fill(SETUP_CODE)
  await page.getByLabel("Email").fill(OWNER.email)
  await page.getByLabel("Password", { exact: true }).fill(OWNER.password)
  await page.getByRole("button", { name: "Create owner account" }).click()
  await expect(page).toHaveURL(/\/setup\/connect$/)

  await page.getByRole("button", { name: "Explore the demo fleet" }).click()
  await expect(page).toHaveURL(/\/setup\/scope$/)
  const chooseTwo = async (p: Page) => {
    await expect(p.getByRole("heading", { name: "Choose what to read" })).toBeVisible()
    await p.getByLabel(/demo-production/).check()
    await p.getByLabel(/demo-uat/).check()
  }
  await shoot(page, "/setup/scope", "setup-scope", chooseTwo)
  await page.getByRole("button", { name: /^Read 2 capacities$/ }).click()
  await expect(page).toHaveURL(/\/setup\/import$/)
  await page.getByRole("button", { name: "Start the import" }).click()
  await expect(page.getByText("Imported", { exact: true })).toBeVisible({ timeout: 180_000 })

  await shoot(page, "/setup/import", "setup-import", async (p) => {
    await expect(p.getByText("Imported", { exact: true })).toBeVisible()
  })

  await page.getByRole("link", { name: "Review your customers" }).click()
  await expect(page).toHaveURL(/\/setup\/customers$/)
  await page.getByRole("button", { name: /^Confirm \d+ customers$/ }).click()
  await expect(page.getByRole("heading", { name: "Fleet" })).toBeVisible()
})

test("the screens after setup", async ({ page }) => {
  await signIn(page)

  await shoot(page, "/", "fleet", async (p) => {
    await expect(p.getByRole("heading", { name: "Fleet" })).toBeVisible()
  })

  // The customer with the most to show: the first one the fleet lists, which needs the most attention.
  const firstCustomer = page.getByRole("table").getByRole("link").first()
  const href = await firstCustomer.getAttribute("href")
  expect(href).toBeTruthy()
  await shoot(page, href!, "customer", async (p) => {
    await expect(p.getByRole("heading", { level: 1 })).toBeVisible()
  })

  // The catalog's coverage table sits below its packs, so the picture starts at the table.
  await shoot(page, "/catalog", "catalog", async (p) => {
    const coverage = p.getByRole("heading", { name: /standard items across/ })
    await expect(coverage).toBeVisible()
    await coverage.evaluate((el) => window.scrollTo(0, el.getBoundingClientRect().top + window.scrollY - 48))
  })

  for (const [path, name, heading] of [
    ["/findings", "findings", "Findings"],
    ["/refresh", "refresh", "Refresh"],
    ["/usage", "usage", "Usage"],
  ] as const) {
    await shoot(page, path, name, async (p) => {
      await expect(p.getByRole("heading", { level: 1, name: heading })).toBeVisible()
    })
  }
})

test("a release rolled out in waves, written and not yet applied", async ({ page }) => {
  await signIn(page)
  await page.goto("/catalog/item?name=Standard-Sales-Summary&kind=PaginatedReport&motion=off")
  await page.getByLabel("Report file (.rdl)").setInputFiles({
    name: "Standard-Sales-Summary.rdl",
    mimeType: "application/xml",
    buffer: Buffer.from(
      '<Report><ReportParameters><ReportParameter Name="Region"><DataType>String</DataType></ReportParameter></ReportParameters><Body /></Report>'
    ),
  })
  await page.getByLabel("Version").fill("2026.11")
  await page.getByRole("button", { name: "Upload" }).click()
  const releases = page.getByRole("table").getByRole("row")
  await expect(releases.nth(1)).toContainText("2026.11")

  await releases.nth(1).getByRole("link", { name: "Roll out" }).click()
  await page.getByRole("radio", { name: /^PROD/ }).check()
  await page.getByRole("radio", { name: /Every customer/ }).check()
  await page.getByLabel("Customers in the first wave").fill("5")
  await page.getByLabel("Customers in each later wave").fill("100")
  await page.getByRole("button", { name: "Write the plan" }).click()
  await expect(page).toHaveURL(/\/changes\/[0-9a-f-]{36}$/)
  const plan = new URL(page.url()).pathname

  await shoot(page, plan, "rollout", async (p) => {
    await expect(p.getByRole("list", { name: "Waves of this rollout" })).toBeVisible()
  })
})
