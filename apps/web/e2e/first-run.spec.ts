import { expect, type Page, test } from "@playwright/test"
import { SETUP_CODE } from "../playwright.config"

/*
 * The first-run journey, in order: a fresh installation asks for its owner,
 * the owner is created, signs out and back in, connects the demo fleet,
 * chooses what to read, imports it, confirms the customers found, and
 * disconnects again.
 * The credentials are made up for this test database, which is dropped on every run.
 */
const OWNER = { email: "owner@e2e.test", password: "a long test passphrase" }

test.describe.configure({ mode: "serial" })

async function fillOwnerForm(page: Page, code: string) {
  await page.getByLabel("Setup code").fill(code)
  await page.getByLabel("Email").fill(OWNER.email)
  await page.getByLabel("Password", { exact: true }).fill(OWNER.password)
  await page.getByRole("button", { name: "Create owner account" }).click()
}

/**
 * No text in a table may run out of its own cell into the next one. Long real
 * names did exactly that: cells do not wrap, so a sentence or a connection
 * string has to be given a box of its own.
 */
async function expectNoSpill(page: Page) {
  const spilled = await page.evaluate(() => {
    const out: string[] = []
    for (const el of document.querySelectorAll("td, td *")) {
      if (![...el.childNodes].some((node) => node.nodeType === 3 && node.textContent?.trim())) continue
      if (getComputedStyle(el).overflowX !== "visible") continue
      const range = document.createRange()
      range.selectNodeContents(el)
      const cell = el.closest("td")!.getBoundingClientRect()
      if (range.getBoundingClientRect().right > cell.right + 1.5) out.push((el.textContent ?? "").trim().slice(0, 50))
    }
    return out
  })
  expect(spilled, "text running out of its table cell").toEqual([])
}

async function signIn(page: Page) {
  await page.goto("/sign-in")
  await page.getByLabel("Email").fill(OWNER.email)
  await page.getByLabel("Password", { exact: true }).fill(OWNER.password)
  await page.getByRole("button", { name: "Sign in" }).click()
  await expect(page.getByRole("button", { name: "Sign out" }).first()).toBeVisible()
}

test("a fresh installation opens setup, whatever page is asked for", async ({ page }) => {
  await page.goto("/")
  await expect(page).toHaveURL(/\/setup$/)
  await expect(page.getByRole("heading", { name: "Create the owner account" })).toBeVisible()

  await page.goto("/sign-in")
  await expect(page).toHaveURL(/\/setup$/)
})

test("an empty form names what is missing in each field", async ({ page }) => {
  await page.goto("/setup")
  await page.getByRole("button", { name: "Create owner account" }).click()

  await expect(page.getByText("That code does not match.")).toBeVisible()
  await expect(page.getByText("Enter an email address")).toBeVisible()
  await expect(page.getByText("Use at least 12 characters.")).toBeVisible()
  await expect(page.getByLabel("Setup code")).toHaveAttribute("aria-invalid", "true")
})

test("a wrong setup code is refused and setup stays open", async ({ page }) => {
  await page.goto("/setup")
  await fillOwnerForm(page, "WRONG-CODE")

  await expect(page.getByText("That code does not match.")).toBeVisible()
  await expect(page).toHaveURL(/\/setup$/)
})

test("the right code creates the owner and moves on to the connect step", async ({ page }) => {
  await page.goto("/setup")
  await fillOwnerForm(page, SETUP_CODE.toLowerCase())

  await expect(page).toHaveURL(/\/setup\/connect$/)
  await expect(page.getByRole("heading", { name: "Connect Power BI" })).toBeVisible()
  await expect(page.getByRole("heading", { name: "Your Power BI" })).toBeVisible()
  // The test server has no Azure CLI sign-in, so the page explains how to get one instead of offering it.
  await expect(page.getByText("az login").first()).toBeVisible()
  await expect(page.getByRole("button", { name: "Connect with this sign-in" })).toHaveCount(0)

  // A service principal can be typed in. What is typed wrong is named at its field, before anyone is asked to sign in.
  await expect(page.getByRole("heading", { name: "A service principal" })).toBeVisible()
  await expect(page.getByRole("heading", { name: "This server's managed identity" })).toHaveCount(0)
  await page.getByRole("button", { name: "Enter its details" }).click()
  await page.getByLabel("Directory (tenant) ID").fill("contoso.example")
  await page.getByRole("button", { name: "Connect with these values" }).click()
  await expect(page.getByText(/Enter the directory \(tenant\) ID/)).toBeVisible()
  await expect(page.getByText(/Enter the application \(client\) ID/)).toBeVisible()
  await expect(page.getByText("Enter the client secret's value.")).toBeVisible()
  await expect(page).toHaveURL(/\/setup\/connect$/)
  await page.getByRole("button", { name: "Not now" }).click()
  const steps = page.getByRole("list", { name: "Setup steps" }).getByRole("listitem")
  await expect(steps.filter({ hasText: "Connect" })).toHaveAttribute("aria-current", "step")
  await expect(steps.filter({ hasText: "Owner account" })).toContainText("(done)")
})

test("setup is closed once an owner exists", async ({ page }) => {
  await page.goto("/setup")
  await expect(page).toHaveURL(/\/sign-in$/)

  await page.goto("/")
  await expect(page).toHaveURL(/\/sign-in$/)
})

test("the owner signs in, and a wrong password is refused without saying which part was wrong", async ({ page }) => {
  await page.goto("/sign-in")
  await page.getByLabel("Email").fill(OWNER.email)
  await page.getByLabel("Password", { exact: true }).fill("not the password")
  await page.getByRole("button", { name: "Sign in" }).click()
  await expect(page.getByText("That email and password do not match an account.")).toBeVisible()

  await page.getByLabel("Password", { exact: true }).fill(OWNER.password)
  await page.getByRole("button", { name: "Sign in" }).click()
  await expect(page.getByRole("heading", { name: "System", level: 1 })).toBeVisible()
  await expect(page).toHaveURL(/\/system$/)

  await page.getByRole("button", { name: "Sign out" }).first().click()
  await expect(page).toHaveURL(/\/sign-in$/)
  await page.goto("/")
  await expect(page).toHaveURL(/\/sign-in$/)
})

test("without a connection the system page says so and leads back to setup", async ({ page }) => {
  await signIn(page)

  await expect(page.getByText("Server connected").first()).toBeVisible()
  await expect(page.getByText(OWNER.email).first()).toBeVisible()
  await expect(page.getByText("Needs a connection")).toBeVisible()
  await expect(page.getByText("Not connected")).toBeVisible()

  await page.getByRole("link", { name: "Continue setup" }).first().click()
  await expect(page).toHaveURL(/\/setup\/connect$/)
})

test("the demo fleet connects and asks what to read, with nothing preselected", async ({ page }) => {
  await signIn(page)
  await page.goto("/setup/connect")
  await page.getByRole("button", { name: "Explore the demo fleet" }).click()

  await expect(page).toHaveURL(/\/setup\/scope$/)
  await expect(page.getByRole("heading", { name: "Choose what to read" })).toBeVisible()
  // Production, UAT, and a capacity with nothing on it yet.
  await expect(page.getByRole("checkbox")).toHaveCount(3)
  await expect(page.getByRole("checkbox", { checked: true })).toHaveCount(0)
  await expect(page.getByRole("button", { name: "Select a capacity" })).toBeDisabled()

  // Leaving without choosing: the overview says a scope is needed and leads back.
  await page.goto("/")
  await expect(page.getByText("Needs a scope")).toBeVisible()
  await page.getByRole("link", { name: "Choose what to read" }).click()
  await expect(page).toHaveURL(/\/setup\/scope$/)
})

test("choosing one capacity puts exactly that one in scope", async ({ page }) => {
  await signIn(page)
  await page.goto("/setup/scope")
  await page.getByLabel(/demo-uat/).check()
  await page.getByRole("button", { name: "Read 1 capacity" }).click()

  await expect(page).toHaveURL(/\/setup\/import$/)
  await expect(page.getByRole("heading", { name: "Import your fleet" })).toBeVisible()
  await expect(page.getByRole("button", { name: "Start the import" })).toBeEnabled()

  await page.goto("/")
  await expect(page.getByText("Needs an import")).toBeVisible()
  await expect(page.getByText("Simulated data. Nothing leaves this machine.")).toBeVisible()
  await expect(page.getByText("Works", { exact: true })).toHaveCount(5)
  // The System page shows the stored choice; it does not ask the source for the full list again.
  await expect(page.getByRole("heading", { name: "Capacities in scope" })).toBeVisible()
  await expect(page.getByRole("listitem").filter({ hasText: "demo-uat" })).toBeVisible()
  await expect(page.getByText("demo-production")).toHaveCount(0)

  // The connect step is done, so it sends the browser back to the app.
  await page.goto("/setup/connect")
  await expect(page).toHaveURL(/\/system$/)

  // The scope can be reopened, showing the current choice.
  await page.getByRole("link", { name: "Change scope" }).click()
  await expect(page.getByLabel(/demo-uat/)).toBeChecked()
  await expect(page.getByLabel(/demo-production/)).not.toBeChecked()
})

test("the import fills the fleet grid, one cell per workspace, and every part reports what it did", async ({ page }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Import your fleet" }).click()
  await expect(page).toHaveURL(/\/setup\/import$/)
  await page.getByRole("button", { name: "Start the import" }).click()

  await expect(page.getByText("Imported", { exact: true })).toBeVisible({ timeout: 60_000 })
  const grid = page.getByRole("group", { name: "Imported workspaces, one cell each" })
  await expect(grid.getByRole("button")).toHaveCount(60)
  await expect(page.getByText("60", { exact: true })).toBeVisible()

  // Every part of the import reports what it did.
  const steps = page.getByRole("list", { name: "Import steps" }).getByRole("listitem")
  await expect(steps).toHaveCount(7)
  await expect(steps.filter({ hasText: "Done" })).toHaveCount(7)
  await expect(steps.filter({ hasText: "Gateways and connections" })).toContainText("connections")
  await expect(steps.filter({ hasText: "How often reports are opened" })).toContainText("days of the activity log")
  await expect(steps.filter({ hasText: "Subscriptions in Power BI" })).toContainText("subscriptions")
  await expect(steps.filter({ hasText: "Who has access to each workspace" })).toContainText("Read from the metadata scan.")

  await page.getByRole("link", { name: "Review your customers" }).click()
  await expect(page).toHaveURL(/\/setup\/customers$/)
})

test("customers are proposed from workspace names, previewed live, and confirmed", async ({ page }) => {
  await signIn(page)
  await expect(page.getByText("Needs a review")).toBeVisible()
  await page.getByRole("link", { name: "Review your customers" }).first().click()

  // The proposal: 60 workspaces are 60 customers.
  const figures = page.getByLabel("What this rule gives")
  await expect(page.getByLabel("Start 1", { exact: true })).toHaveValue("UAT_")
  await expect(page.getByLabel("Environment for start 1")).toHaveValue("UAT")
  await expect(figures).toContainText("60")
  await expect(page.getByRole("button", { name: "Confirm 60 customers" })).toBeEnabled()

  // A start that matches nothing leaves every workspace unmatched. That is said plainly, and it is not a dead end:
  // someone starting fresh beside what is there may want exactly that, so the rule can still be used.
  await page.getByLabel("Start 1", { exact: true }).fill("NOPE-")
  await expect(page.getByText("No workspace follows this rule")).toBeVisible()
  await expect(page.getByText(/That is right if you are starting fresh/)).toBeVisible()
  await expect(page.getByRole("button", { name: "Use this rule" })).toBeEnabled()
  // What a new customer would be called follows the rule as it is typed.
  await expect(page.getByRole("list", { name: "Workspace names for this customer" }).getByRole("listitem")).toHaveText(["NOPE-ContosoWorkspace, UAT"])

  await page.getByRole("button", { name: "Use the proposed rule" }).click()
  await page.getByRole("button", { name: "Confirm 60 customers" }).click()

  // With customers confirmed there is a fleet to show.
  await expect(page).toHaveURL(/\/$/)
  await expect(page.getByRole("heading", { name: "Fleet" })).toBeVisible()
  await expect(page.getByText("60 customers.")).toBeVisible()

  await page.getByRole("link", { name: "System", exact: true }).click()
  await expect(page.getByText("Customers confirmed")).toBeVisible()
  await expect(page.getByRole("heading", { name: "Imported", exact: true })).toBeVisible()
  await expect(page.getByText("paginated")).toBeVisible()
  await expect(page.getByText("on 1 gateway")).toBeVisible()
  await expect(page.getByRole("link", { name: "Change the naming rule" })).toBeVisible()
})

test("the fleet shows one cell per customer, can be searched and filtered, and opens a customer", async ({ page }) => {
  await signIn(page)
  await expect(page).toHaveURL(/\/$/)

  const grid = page.getByRole("group", { name: "Fleet, 60 customers" })
  await expect(grid.getByRole("button")).toHaveCount(60)
  const rows = page.getByRole("table").getByRole("row")
  await expect(rows).toHaveCount(61)
  await expectNoSpill(page)

  // Searching narrows the table and is kept in the address.
  await page.getByLabel("Search customers").fill("birch")
  await expect(page).toHaveURL(/q=birch/)
  await expect(rows).toHaveCount(4)
  await page.getByLabel("Search customers").fill("no such customer")
  await expect(page.getByText("No customer matches")).toBeVisible()
  await page.getByLabel("Search customers").fill("")
  await expect(rows).toHaveCount(61)

  // A customer page lists what it has, each item with a link into Power BI.
  await page.getByRole("link", { name: "AlderBuilders" }).click()
  await expect(page).toHaveURL(/\/customers\//)
  await expect(page.getByRole("heading", { name: "AlderBuilders" })).toBeVisible()
  for (const section of ["Workspaces", "Semantic models", "Reports", "Connections", "Access"]) {
    await expect(page.getByRole("heading", { name: new RegExp("^" + section) })).toBeVisible()
  }
  await expect(page.getByText("Used by a model")).toBeVisible()
  await expect(page.getByText("Its name")).toBeVisible()
  await expectNoSpill(page)
  // A customer's page sits below the fleet, so Fleet stays lit in the rail.
  await expect(page.getByRole("link", { name: "Fleet", exact: true }).first()).toHaveAttribute("data-below", "true")
  const open = page.getByRole("link", { name: "Open UAT_AlderBuilders in Power BI (new tab)" })
  await expect(open).toHaveAttribute("href", /^https:\/\/app\.powerbi\.com\/groups\//)

  await page.getByRole("link", { name: "Fleet", exact: true }).first().click()
  await expect(page).toHaveURL(/\/$/)
})

test("the catalog lists the standard items, shows who lacks one, and takes a ruling", async ({ page }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Catalog", exact: true }).click()
  await expect(page).toHaveURL(/\/catalog$/)
  await expect(page.getByRole("heading", { name: /standard items across \d+ customers/ })).toBeVisible()

  // The kind filter is kept in the address.
  await page.getByRole("link", { name: /^Semantic models/ }).click()
  await expect(page).toHaveURL(/kind=SemanticModel/)
  await expect(page.getByText("Paginated report", { exact: true })).toHaveCount(0)

  // Ruling an item out of the standard set is marked as the operator's decision and can be undone.
  const first = page.getByRole("row").nth(1)
  const toggle = first.getByRole("switch")
  await expect(toggle).toBeChecked()
  await toggle.click()
  await expect(toggle).not.toBeChecked()
  await expect(first).toContainText("Your decision")
  await first.getByRole("button", { name: /Undo/ }).click()
  await expect(toggle).toBeChecked()
  await expect(first).toContainText("Worked out from coverage")

  // An item page names the customers without it; each one links to its page.
  await page.getByRole("link", { name: "All" }).click()
  await page.getByRole("row").nth(1).getByRole("link").click()
  await expect(page).toHaveURL(/\/catalog\/item\?/)
  await expect(page.getByRole("heading", { name: /^Customers without it/ })).toBeVisible()
})

test("reports the same customers have are offered as a pack, which then holds each customer to it", async ({ page }) => {
  await signIn(page)
  await page.goto("/catalog")

  // One customer in five has the same four add-on reports. Nobody has said so; it is worked out and offered.
  const packs = page.getByRole("region", { name: "Packs" })
  await expect(packs.getByRole("heading", { name: "This looks like a pack" })).toBeVisible()
  await expect(packs).toContainText("4 reports that the same 12 customers have")
  await expect(packs).toContainText("Premium-Benchmark-Detail")

  // A pack needs a name before it is one.
  await packs.getByRole("button", { name: "Make it a pack" }).click()
  await expect(packs.getByRole("alert")).toHaveText("Give the pack a name.")
  await packs.getByLabel("Call it").fill("Premium")
  await packs.getByRole("button", { name: "Make it a pack" }).click()

  await expect(page).toHaveURL(/\/catalog\/pack\//)
  await expect(page.getByRole("heading", { level: 1, name: "Premium" })).toBeVisible()
  await expect(page.getByRole("region", { name: /^In this pack/ }).getByRole("row")).toHaveCount(5)
  // No release of these was uploaded, and the page says what that means before a plan runs into it.
  await expect(page.getByText("None uploaded, so a plan cannot publish it").first()).toBeVisible()

  // Two of the twelve lack a report. Before the pack existed nothing could say so.
  const customers = page.getByRole("region", { name: "Customers" })
  await expect(customers.locator("dl")).toContainText("Given the pack12")
  await expect(customers.locator("dl")).toContainText("Of those, lacking part of it2")
  await customers.getByLabel("Only customers that have the pack or some of it").check()
  await expect(customers.getByRole("row")).toHaveCount(13)
  await expectNoSpill(page)

  // The customer's own page says what it lacks and through which pack it is expected.
  const lacking = customers.getByRole("row").filter({ hasText: "Lacks 1" }).first()
  await expect(lacking.getByRole("switch")).toBeChecked()
  await lacking.getByRole("link").click()
  await expect(page).toHaveURL(/\/customers\//)
  await expect(page.getByRole("region", { name: /^Missing/ })).toContainText("from the pack Premium")
  const own = page.getByRole("region", { name: /^Packs/ })
  await expect(own).toContainText("Has 3 of 4")

  // Taking the pack back removes nothing: the reports stay and are named as from a pack it was not given.
  await own.getByRole("switch").click()
  await expect(own.getByRole("switch")).not.toBeChecked()
  await expect(own).toContainText("Has 3 of 4 without the pack")
  await expect(page.getByRole("region", { name: /^From a pack it was not given/ })).toContainText("in Premium")
  await own.getByRole("switch").click()
  await expect(own.getByRole("switch")).toBeChecked()
  await expect(page.getByRole("region", { name: /^From a pack it was not given/ })).toHaveCount(0)

  // In the catalog the reports say which pack they are in, and are not standard because of it.
  await page.goto("/catalog")
  const row = page.getByRole("row").filter({ hasText: "Premium-Benchmark-Detail" })
  await expect(row).toContainText("in Premium")
  await expect(row).toContainText("In a pack, so not standard")
  await expect(page.getByRole("region", { name: "Packs" })).toContainText("2 customers lack part of it")

  // A new customer can be given the pack while it is onboarded.
  await page.goto("/changes/onboard")
  await expect(page.getByRole("group", { name: "Packs this customer is given" }).getByLabel(/Premium/)).not.toBeChecked()

  // Removing the pack leaves the reports where they are, and it looks like a pack again.
  await page.goto("/catalog")
  await page.getByRole("region", { name: "Packs" }).getByRole("link", { name: "Premium" }).click()
  await page.getByRole("button", { name: "Remove this pack" }).click()
  await expect(page.getByRole("dialog")).toContainText("Nothing in Power BI changes.")
  await page.getByRole("dialog").getByRole("button", { name: "Remove the pack" }).click()
  await expect(page).toHaveURL(/\/catalog$/)
  await expect(page.getByRole("region", { name: "Packs" }).getByRole("heading", { name: "This looks like a pack" })).toBeVisible()
})

test("connections, refresh and access are each shown for the whole fleet", async ({ page }) => {
  await signIn(page)

  await page.getByRole("link", { name: "Connections", exact: true }).click()
  await expect(page).toHaveURL(/\/connections$/)
  await expect(page.getByText("demo-gateway-uat").first()).toBeVisible()
  await expect(page.getByText("Matched by name").first()).toBeVisible()
  await expectNoSpill(page)
  // The demo fleet has one customer whose models point at a connection nobody can see.
  await expect(page.getByText("Some models read from a data source that is not listed here")).toBeVisible()
  await page.getByLabel("Search connections").fill("AlderBuilders")
  await expect(page).toHaveURL(/q=AlderBuilders/)
  await expect(page.getByRole("table").getByRole("row")).toHaveCount(3)

  await page.getByRole("link", { name: "Refresh", exact: true }).click()
  await expect(page).toHaveURL(/\/refresh$/)
  await expect(page.getByRole("heading", { name: "Models that need a look" })).toBeVisible()
  await expect(page.getByText("No refresh on record", { exact: true })).toBeVisible()

  // How fresh each customer's data is, against a promise an owner can change. The oldest come first.
  await expect(page.getByRole("heading", { name: "How fresh each customer's data is" })).toBeVisible()
  await expect(page.getByText(/The promise: a customer's data is no more than 24 hours old\./)).toBeVisible()
  const ages = page.getByRole("table", { name: "Customers by how old their data is" }).getByRole("row")
  await expect(ages.nth(1)).toContainText("older than promised")
  await expectNoSpill(page)
  await page.getByRole("button", { name: "Change", exact: true }).click()
  await page.getByLabel("How old may a customer's data be, in hours?").fill("0")
  await page.getByRole("button", { name: "Save" }).click()
  await expect(page.getByRole("alert")).toContainText("Give a number of hours from 1 to 720.")
  await page.getByLabel("How old may a customer's data be, in hours?").fill("36")
  await page.getByRole("button", { name: "Save" }).click()
  await expect(page.getByText(/no more than 36 hours old\./)).toBeVisible()
  await page.getByRole("button", { name: "Change", exact: true }).click()
  await page.getByLabel("How old may a customer's data be, in hours?").fill("24")
  await page.getByRole("button", { name: "Save" }).click()
  await expect(page.getByText(/no more than 24 hours old\./)).toBeVisible()

  // One model can be held to its own promise, for every customer that has it, and back to the fleet's.
  const models = page.getByRole("table", { name: "Semantic models by what they are held to" }).getByRole("row")
  const first = models.nth(1)
  const model = (await first.getByRole("cell").first().textContent())!.trim()
  await expect(first).toContainText("24 hours, the fleet's")
  await first.getByRole("button", { name: `Change what ${model} is held to` }).click()
  await page.getByLabel(`Hours promised for ${model}`).fill("720")
  await page.getByRole("form", { name: `What ${model} is held to` }).getByRole("button", { name: "Save" }).click()
  await expect(models.filter({ hasText: model })).toContainText("30 days, its own")
  await expectNoSpill(page)
  await models.filter({ hasText: model }).getByRole("button", { name: `Change what ${model} is held to` }).click()
  await page.getByRole("radio", { name: /The fleet's promise/ }).check()
  await page.getByRole("form", { name: `What ${model} is held to` }).getByRole("button", { name: "Save" }).click()
  await expect(models.filter({ hasText: model })).toContainText("24 hours, the fleet's")

  await page.getByRole("link", { name: "Access", exact: true }).click()
  await expect(page).toHaveURL(/\/access$/)
  await expect(page.getByRole("heading", { name: "What most workspaces share" })).toBeVisible()
  await expect(page.getByText("Reporting Admins")).toBeVisible()
  await expect(page.getByText("60 of 60").first()).toBeVisible()
})

test("usage shows four weeks of opened reports, the standard reports nobody opens, and can be switched off", async ({ page }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Usage", exact: true }).click()
  await expect(page).toHaveURL(/\/usage$/)

  // The import read four weeks, so there is no note about days still to read.
  await expect(page.getByText("Opened in Power BI", { exact: true })).toBeVisible()
  await expect(page.getByText(/have been read so far/)).toHaveCount(0)
  await expect(page.getByRole("table", { name: "Times opened, each day of the last four weeks, by day" })).toBeAttached()
  await expectNoSpill(page)

  // The two standard reports the demo fleet never opens come first, opened by nobody.
  const items = page.getByRole("region", { name: "Standard reports, least used first" }).getByRole("row")
  for (const name of ["Standard-Budget-Listing", "Assets-Analysis"]) {
    await expect(items.filter({ hasText: name }).getByRole("cell").nth(2)).toHaveText(/^0 of \d+ customers$/)
  }

  // The least active customer leads to its page, which shows its own four weeks and each report's use.
  const customers = page.getByRole("region", { name: "Customers, least active first" })
  await customers.getByRole("row").nth(1).getByRole("link").click()
  await expect(page).toHaveURL(/\/customers\//)
  await expect(page.getByRole("heading", { name: "Usage in the last four weeks" })).toBeVisible()
  await expect(page.getByRole("columnheader", { name: "Opened, 4 weeks" })).toBeVisible()
  await expectNoSpill(page)

  // Switched off, the Usage screen says that only what PBI-Ops hands out is counted. Then back on.
  await page.goto("/system")
  const reading = page.getByRole("switch", { name: /Read Power BI's activity log/ })
  await expect(reading).toBeChecked()
  await reading.click()
  await expect(reading).not.toBeChecked()
  await page.getByRole("link", { name: "Usage", exact: true }).click()
  await expect(page.getByText("Reading the activity log is switched off")).toBeVisible()
  await page.getByRole("link", { name: "Switch it on in System" }).click()
  await expect(page).toHaveURL(/\/system#usage$/)
  await page.getByRole("switch", { name: /Read Power BI's activity log/ }).click()
  await expect(page.getByRole("switch", { name: /Read Power BI's activity log/ })).toBeChecked()
})

test("findings list what needs attention, and one can be dismissed and brought back", async ({ page }) => {
  await signIn(page)

  await page.getByRole("link", { name: "Findings", exact: true }).click()
  await expect(page).toHaveURL(/\/findings$/)
  await expect(page.getByRole("heading", { name: "What was found" })).toBeVisible()
  await expectNoSpill(page)

  const filter = page.getByRole("navigation", { name: "Filter findings" })
  const count = async (name: string) => Number(await filter.getByRole("link", { name }).locator("[data-numeric]").textContent())
  const critical = await count("Critical")
  expect(critical).toBeGreaterThan(0)
  expect(await count("Dismissed")).toBe(0)

  await filter.getByRole("link", { name: "Critical" }).click()
  await expect(page).toHaveURL(/show=critical/)
  const rows = page.getByRole("table").getByRole("row")
  await expect(rows).toHaveCount(critical + 1)
  await expect(rows.nth(1).getByText("Refresh failed", { exact: true })).toBeVisible()
  await expect(rows.nth(1).getByRole("link", { name: /in Power BI/ })).toHaveAttribute("href", /^https:\/\/app\.powerbi\.com\/groups\//)

  // Dismissing takes it off the open list and keeps it where it can be brought back.
  await rows.nth(1).getByRole("button", { name: /^Dismiss: Refresh failed/ }).click()
  await expect(rows).toHaveCount(critical)
  expect(await count("Critical")).toBe(critical - 1)
  expect(await count("Dismissed")).toBe(1)

  await filter.getByRole("link", { name: "Dismissed" }).click()
  await expect(page).toHaveURL(/show=dismissed/)
  await expect(rows).toHaveCount(2)
  await expect(rows.nth(1).getByText(/^Dismissed /)).toBeVisible()
  await rows.nth(1).getByRole("button", { name: /^Bring back: Refresh failed/ }).click()
  await expect(page.getByText("Nothing has been dismissed")).toBeVisible()
  await page.getByRole("link", { name: "Show every open finding" }).click()
  await expect(page).toHaveURL(/\/findings$/)
  expect(await count("Critical")).toBe(critical)

  // A finding leads to its customer, and a customer that is not healthy leads back to its findings.
  await filter.getByRole("link", { name: "Critical" }).click()
  await rows.nth(1).getByRole("cell").nth(1).getByRole("link").click()
  await expect(page).toHaveURL(/\/customers\//)
  await expect(page.getByRole("link", { name: "See its findings" })).toBeVisible()
  await expect(page.locator("header").locator('[data-status="unhealthy"]')).toBeVisible()
  await page.getByRole("link", { name: "See its findings" }).click()
  await expect(page).toHaveURL(/\/findings\?q=/)
  await expect(page.getByRole("table").getByText("Refresh failed", { exact: true }).first()).toBeVisible()
})

test("the import shows up in the history, and the receipt says nothing was sent for the demo fleet", async ({ page }) => {
  await signIn(page)

  await page.getByRole("link", { name: "Imports" }).click()
  await expect(page).toHaveURL(/\/imports$/)
  const rows = page.getByRole("row")
  await expect(rows).toHaveCount(2) // the header and one import
  await expect(rows.nth(1)).toContainText("Imported")
  await expect(rows.nth(1)).toContainText("60")

  await page.getByRole("link", { name: "API receipt" }).click()
  await expect(page).toHaveURL(/\/receipt$/)
  await expect(page.getByText("Nothing has been sent to Microsoft")).toBeVisible()
  await expect(page.getByRole("link", { name: "API receipt" })).toHaveAttribute("data-status", "active")
})

test("a new customer is planned step by step, applied in the demo fleet, found by the next import and removed again", async ({ page }) => {
  await signIn(page)

  await page.getByRole("link", { name: "Changes", exact: true }).click()
  await expect(page).toHaveURL(/\/changes$/)
  await expect(page.getByText("No plans yet")).toBeVisible()
  // The demo fleet lives on this machine, so changing it is not locked.
  await expect(page.getByText("Applying is locked")).toHaveCount(0)

  await page.getByRole("link", { name: "Onboard a customer" }).click()
  await expect(page).toHaveURL(/\/changes\/onboard$/)
  await page.getByRole("button", { name: "Write the plan" }).click()
  await expect(page.getByText("Give the customer a name.")).toBeVisible()

  // The workspace names and where the connections point follow the name as it is typed.
  await page.getByLabel("Customer name").fill("E2eNewco")
  await expect(page.getByText("UAT_E2eNewco", { exact: true })).toBeVisible()
  await expect(page.getByLabel(/UAT_E2eNewco-Warehouse/)).toHaveValue("demo-sql.internal;e2enewco_uat")
  await page.getByRole("button", { name: "Write the plan" }).click()

  // The plan is the preview: every step, in order, and nothing done yet.
  await expect(page).toHaveURL(/\/changes\/[0-9a-f-]{36}$/)
  await expect(page.getByRole("heading", { name: "Onboard E2eNewco" })).toBeVisible()
  await expect(page.locator("header").locator('[data-status="pending"]')).toHaveText("Draft")
  const steps = page.getByRole("table").getByRole("row")
  await expect(steps).toHaveCount(7)
  await expect(steps.nth(1)).toContainText("Create workspace UAT_E2eNewco on capacity demo-uat.")
  await expect(page.getByText(/no release uploaded/)).toBeVisible()
  await expectNoSpill(page)
  await expect(page.getByRole("link", { name: "Changes", exact: true }).first()).toHaveAttribute("data-status", "active")

  // Applying asks once more, and says whether anything is removed.
  await page.getByRole("button", { name: "Apply plan" }).click()
  await expect(page.getByRole("dialog")).toContainText("None of them removes anything.")
  await page.getByRole("dialog").getByRole("button", { name: "Apply", exact: true }).click()
  await expect(page.locator("header").locator('[data-status="succeeded"]')).toBeVisible({ timeout: 30_000 })
  await expect(page.getByRole("table").locator('[data-status="succeeded"]')).toHaveCount(6)
  await expect(page.getByRole("button", { name: "Apply plan" })).toHaveCount(0)

  // The fleet was read again, and the customer the plan made is in it.
  await expect(async () => {
    await page.goto("/?q=E2eNewco")
    await expect(page.getByRole("link", { name: "E2eNewco" })).toBeVisible({ timeout: 2_000 })
  }).toPass({ timeout: 30_000 })
  await page.getByRole("link", { name: "E2eNewco" }).click()
  await expect(page.getByRole("heading", { name: "E2eNewco" })).toBeVisible()
  await expect(page.getByText("UAT_E2eNewco-Warehouse")).toBeVisible()

  // Offboarding is planned from the customer's page, and every one of its steps removes something.
  await page.getByRole("button", { name: "Plan offboarding" }).click()
  await expect(page.getByRole("heading", { name: "Offboard E2eNewco" })).toBeVisible()
  await expect(steps).toHaveCount(4)
  await expect(page.getByRole("table").getByText("Removes", { exact: true })).toHaveCount(3)
  await page.getByRole("button", { name: "Apply plan" }).click()
  await expect(page.getByRole("dialog")).toContainText("3 of them remove something, and that cannot be undone from here.")
  await page.getByRole("dialog").getByRole("button", { name: "Apply and remove" }).click()
  await expect(page.locator("header").locator('[data-status="succeeded"]')).toBeVisible({ timeout: 30_000 })

  await expect(async () => {
    await page.goto("/?q=E2eNewco")
    await expect(page.getByText("No customer matches")).toBeVisible({ timeout: 2_000 })
  }).toPass({ timeout: 30_000 })

  // Both plans are kept as the record of what was done.
  await page.getByRole("link", { name: "Changes", exact: true }).first().click()
  const plans = page.getByRole("table").getByRole("row")
  await expect(plans).toHaveCount(3)
  await expect(plans.nth(1)).toContainText("Offboard E2eNewco")
  await expect(plans.nth(1)).toContainText("3 of 3")
  await expect(plans.nth(2)).toContainText("Onboard E2eNewco")
  await expectNoSpill(page)
})

test("a release is uploaded, rolled out in waves with a stop after the first, and reaches the customer that lacked it", async ({ page }) => {
  await signIn(page)
  await page.goto("/catalog/item?name=Standard-Sales-Summary&kind=PaginatedReport")
  await expect(page.getByText("No release yet")).toBeVisible()
  await expect(page.getByRole("heading", { name: /^Customers without it\s*1$/ })).toBeVisible()

  // A file that is not a report is refused, with the reason.
  const file = page.getByLabel("Report file (.rdl)")
  await file.setInputFiles({ name: "Standard-Sales-Summary.rdl", mimeType: "application/xml", buffer: Buffer.from("not a report") })
  await page.getByRole("button", { name: "Upload" }).click()
  await expect(page.getByText(/This is not a paginated report definition/)).toBeVisible()

  await file.setInputFiles({ name: "Standard-Sales-Summary.rdl", mimeType: "application/xml", buffer: Buffer.from("<Report><Body /></Report>") })
  await page.getByLabel("Version").fill("2026.11")
  await page.getByRole("button", { name: "Upload" }).click()
  const releases = page.getByRole("table").getByRole("row")
  await expect(releases).toHaveCount(2)
  await expect(releases.nth(1)).toContainText("2026.11")
  await expect(releases.nth(1)).toContainText("Newest: the one plans publish")
  await expectNoSpill(page)

  // The rollout is written as a plan: who gets it, how many go first, and whether it waits.
  await releases.nth(1).getByRole("link", { name: "Roll out" }).click()
  await expect(page).toHaveURL(/\/changes\/rollout\?release=/)
  await expect(page.getByRole("heading", { name: "Roll out Standard-Sales-Summary 2026.11" })).toBeVisible()
  await expect(page.getByText("The 1 that lack it get it too.")).toBeVisible()
  await page.getByRole("radio", { name: /Every customer/ }).check()
  await page.getByLabel("Customers in the first wave").fill("0")
  await page.getByRole("button", { name: "Write the plan" }).click()
  await expect(page.getByText("Use a number from 1 to 1,000.")).toBeVisible()
  await page.getByLabel("Customers in the first wave").fill("2")
  await page.getByLabel("Customers in each later wave").fill("30")
  await expect(page.getByRole("checkbox", { name: /Wait for me after the first wave/ })).toBeChecked()
  await page.getByRole("button", { name: "Write the plan" }).click()

  await expect(page.getByRole("heading", { name: "Roll out Standard-Sales-Summary 2026.11 to 60 customers" })).toBeVisible()
  const waves = page.getByRole("list", { name: "Waves of this rollout" }).getByRole("listitem")
  await expect(waves).toHaveCount(3)
  await expect(waves.nth(0)).toContainText("0/2")
  await expect(waves.nth(1)).toContainText("0/30")
  await expect(waves.nth(2)).toContainText("0/28")
  await expect(page.getByText("1 customer gets this item for the first time.")).toBeVisible()
  await expectNoSpill(page)

  // It goes to the first two, then waits for a person.
  await page.getByRole("button", { name: "Apply plan" }).click()
  await page.getByRole("dialog").getByRole("button", { name: "Apply", exact: true }).click()
  await expect(page.locator("header").locator('[data-status="paused"]')).toBeVisible({ timeout: 30_000 })
  await expect(page.getByText("The first wave is done. Check it, then continue with the rest.")).toBeVisible()
  await expect(waves.nth(0)).toHaveAttribute("data-state", "done")
  await expect(waves.nth(1)).toHaveAttribute("data-state", "gate")
  await expect(waves.nth(2)).toHaveAttribute("data-state", "pending")

  await page.getByRole("button", { name: "Continue" }).click()
  await expect(page.locator("header").locator('[data-status="succeeded"]')).toBeVisible({ timeout: 60_000 })
  for (const wave of [0, 1, 2]) await expect(waves.nth(wave)).toHaveAttribute("data-state", "done")
  await expect(waves.nth(2)).toContainText("28/28")

  // The import that follows shows the report where it was missing.
  await expect(async () => {
    await page.goto("/catalog/item?name=Standard-Sales-Summary&kind=PaginatedReport")
    await expect(page.getByText("Every customer has it.")).toBeVisible({ timeout: 2_000 })
  }).toPass({ timeout: 30_000 })
})

test("a second release says what changed, is checked before it goes out, and its rollout is taken back", async ({ page }) => {
  await signIn(page)
  await page.goto("/catalog/item?name=Standard-Sales-Summary&kind=PaginatedReport")

  // A new version of the report, which now asks for something the one before did not.
  const definition =
    '<Report><ReportParameters><ReportParameter Name="Region"><DataType>String</DataType></ReportParameter></ReportParameters><Body /></Report>'
  await page.getByLabel("Report file (.rdl)").setInputFiles({ name: "Standard-Sales-Summary.rdl", mimeType: "application/xml", buffer: Buffer.from(definition) })
  await page.getByLabel("Version").fill("2026.12")
  await page.getByRole("button", { name: "Upload" }).click()
  const releases = page.getByRole("table").getByRole("row")
  await expect(releases).toHaveCount(3)

  // Its page says what changed since the release before, and what that asks of others.
  await releases.nth(1).getByRole("link", { name: /^Release 2026\.12/ }).click()
  await expect(page).toHaveURL(/\/catalog\/release\//)
  await expect(page.getByRole("heading", { level: 1, name: "Standard-Sales-Summary, release 2026.12" })).toBeVisible()
  const changes = page.getByRole("region", { name: "What changed since release 2026.11" })
  await expect(changes).toContainText("Parameter Region is new and needs a value")
  await expect(changes).toContainText("Something outside the report has to change with it.")
  const checks = page.getByRole("region", { name: "Checked before it goes out" })
  await expect(checks).toContainText("A system that exports this report through the host API, sending what release 2026.11 took, has to change with it.")
  await expect(checks).toContainText("Nothing here stops a rollout.")
  await expect(page.getByRole("region", { name: "What is in it" })).toContainText("Needs one")
  await expect(page.getByText("As far as plans know, no customer is on this release.")).toBeVisible()
  await expectNoSpill(page)

  // The rollout form repeats what was found, and the plan carries it.
  await page.getByRole("link", { name: "Roll out", exact: true }).click()
  await expect(page.getByRole("heading", { name: "Roll out Standard-Sales-Summary 2026.12" })).toBeVisible()
  await expect(page.getByRole("region", { name: "Checked before it goes out" })).toContainText("Whoever sends parameters")
  await page.getByLabel("Customers in each later wave").fill("100")
  await page.getByRole("checkbox", { name: /Wait for me after the first wave/ }).uncheck()
  await page.getByRole("button", { name: "Write the plan" }).click()
  await expect(page.getByRole("heading", { name: "Roll out Standard-Sales-Summary 2026.12 to 60 customers" })).toBeVisible()
  await expect(page.getByRole("region", { name: "Know before applying" })).toContainText("Checked before it goes out, whoever sends parameters")
  // A plan that has done nothing has nothing to take back, and does not offer to.
  await expect(page.getByRole("region", { name: "Taking it back" })).toHaveCount(0)

  await page.getByRole("button", { name: "Apply plan" }).click()
  await page.getByRole("dialog").getByRole("button", { name: "Apply", exact: true }).click()
  await expect(page.locator("header").locator('[data-status="succeeded"]')).toBeVisible({ timeout: 60_000 })

  // Once it is over it can be taken back: everyone got 2026.11 from the earlier rollout, so everyone goes back to it.
  const back = page.getByRole("region", { name: "Taking it back" })
  await expect(back).toContainText("This rollout published release 2026.12 to 60 customers.")
  await back.getByRole("button", { name: "Plan a rollback" }).click()
  await expect(page.getByRole("dialog")).toContainText("PBI-Ops keeps no copy of what a rollout replaces")
  await page.getByRole("dialog").getByRole("button", { name: "Write the plan" }).click()

  await expect(page.getByRole("heading", { name: "Roll back Standard-Sales-Summary 2026.12 for 60 customers" })).toBeVisible()
  await expect(page.getByRole("table").getByRole("row").nth(1)).toContainText("with release 2026.11")
  await expect(page.getByRole("region", { name: "Taking it back" })).toHaveCount(0)
  await expectNoSpill(page)
  await page.getByRole("button", { name: "Apply plan" }).click()
  await page.getByRole("dialog").getByRole("button", { name: "Apply", exact: true }).click()
  await expect(page.locator("header").locator('[data-status="succeeded"]')).toBeVisible({ timeout: 60_000 })

  // The record of which release is where follows: nobody is on 2026.12 any more, and it can be deleted.
  await page.goto("/catalog/item?name=Standard-Sales-Summary&kind=PaginatedReport")
  await page.getByRole("table").getByRole("row").nth(1).getByRole("link", { name: /^Release 2026\.12/ }).click()
  await expect(page.getByText("As far as plans know, no customer is on this release.")).toBeVisible()
  await page.goBack()
  await page.getByRole("button", { name: "Delete release 2026.12" }).click()
  await expect(page.getByRole("table").getByRole("row")).toHaveCount(2)
})

test("a customer can be onboarded without connections or access, and a release can go to one customer alone", async ({ page }) => {
  await signIn(page)
  await page.goto("/changes/onboard")
  // The demo fleet lives on this machine: nothing here is carried out in Power BI, and nothing says it is.
  await expect(page.getByText("Applying changes Power BI")).toHaveCount(0)

  await page.getByLabel("Customer name").fill("E2eBare")
  const grants = page.getByRole("group", { name: "Access" }).getByRole("checkbox")
  await expect(grants.first()).toBeChecked()
  for (const grant of await grants.all()) await grant.uncheck()
  await expect(page.getByLabel(/UAT_E2eBare-Warehouse/)).toBeVisible()
  await page.getByRole("checkbox", { name: /Create this customer's connections/ }).uncheck()
  await expect(page.getByLabel(/UAT_E2eBare-Warehouse/)).toHaveCount(0)
  await page.getByRole("button", { name: "Write the plan" }).click()

  await expect(page.getByRole("heading", { name: "Onboard E2eBare" })).toBeVisible()
  await expect(page.getByText("No access is added, as asked.", { exact: false })).toBeVisible()
  await expect(page.getByText("No connection is created, as asked.", { exact: false })).toBeVisible()
  const steps = page.getByRole("table").getByRole("row")
  await expect(steps.nth(1)).toContainText("Create workspace UAT_E2eBare")
  await expect(page.getByRole("table").getByText(/Create connection|Give .* the .* role|Point .* at connection/)).toHaveCount(0)
  await page.getByRole("button", { name: "Throw this draft away" }).click()
  await expect(page).toHaveURL(/\/changes$/)

  // One customer, named: it gets the release whether or not it has the report.
  await page.goto("/catalog/item?name=Standard-Sales-Summary&kind=PaginatedReport")
  await page.getByRole("table").getByRole("row").nth(1).getByRole("link", { name: "Roll out" }).click()
  await page.getByRole("radio", { name: /One customer/ }).check()
  await expect(page.getByLabel("Customers in the first wave")).toBeHidden()
  await page.getByRole("button", { name: "Write the plan" }).click()
  await expect(page.getByText("Type the name of one of your customers.")).toBeVisible()
  await page.getByLabel("Customer", { exact: true }).fill("alderbuilders")
  await page.getByRole("button", { name: "Write the plan" }).click()

  await expect(page.getByRole("heading", { name: "Roll out Standard-Sales-Summary 2026.11 to 1 customer" })).toBeVisible()
  const rollout = page.getByRole("table").getByRole("row")
  await expect(rollout.nth(1)).toContainText("Standard-Sales-Summary in UAT_AlderBuilders")
  for (const row of (await rollout.all()).slice(1)) await expect(row).toContainText("AlderBuilders")
  await expectNoSpill(page)
  await page.getByRole("button", { name: "Throw this draft away" }).click()
  await expect(page).toHaveURL(/\/changes$/)
})

test("a report no customer has yet is added from the catalog, goes to one customer first, and leaves with its last release", async ({ page }) => {
  await signIn(page)
  await page.goto("/catalog/item?name=E2e-New-Report&kind=PaginatedReport")
  await expect(page.getByText("No such item")).toBeVisible()

  // Its file is the way in: the name follows the file until one is typed.
  await page.goto("/catalog")
  await page.getByRole("button", { name: "Add a report" }).click()
  const form = page.getByRole("form", { name: "Add a report" })
  await expect(form.getByRole("button", { name: "Add to the catalog" })).toBeDisabled()
  await form.getByLabel("Report file (.rdl or .pbix)").setInputFiles({
    name: "E2e-New-Report.rdl",
    mimeType: "application/xml",
    buffer: Buffer.from("<Report><Body /></Report>"),
  })
  await expect(form.getByLabel("Name")).toHaveValue("E2e-New-Report")
  await expectNoSpill(page)
  await form.getByRole("button", { name: "Add to the catalog" }).click()

  // Its page opens, and says what it is: something no customer has.
  await expect(page).toHaveURL(/\/catalog\/item\?/)
  await expect(page.getByRole("heading", { name: "E2e-New-Report" })).toBeVisible()
  await expect(page.getByText("No customer has it yet", { exact: true })).toBeVisible()
  await expect(page.getByRole("heading", { name: /Customers without it/ })).toBeHidden()
  await expect(page.getByRole("table").getByRole("row")).toHaveCount(2)
  await expectNoSpill(page)

  // In the list it is told apart from what customers have. Uploading alone makes nothing standard:
  // where there are customers, it is standard only once someone rules so.
  await page.goto("/catalog?kind=PaginatedReport")
  const listed = page.getByRole("row", { name: /E2e-New-Report/ })
  await expect(listed).toContainText("No customer has it yet")
  await expect(listed).toContainText("Uploaded, not standard")
  await expect(listed.getByRole("switch")).not.toBeChecked()
  await listed.getByRole("link", { name: "E2e-New-Report" }).click()

  // Nobody has it, so there is nothing to update: the rollout starts on one customer.
  await page.getByRole("table").getByRole("row").nth(1).getByRole("link", { name: "Roll out" }).click()
  await expect(page.getByRole("radio", { name: /Customers that have it/ })).toBeDisabled()
  await expect(page.getByText("No customer has it yet, so there is nothing to update.")).toBeVisible()
  await expect(page.getByRole("radio", { name: /One customer/ })).toBeChecked()
  await expectNoSpill(page)
  await page.getByLabel("Customer", { exact: true }).fill("alderbuilders")
  await page.getByRole("button", { name: "Write the plan" }).click()

  await expect(page.getByRole("heading", { name: "Roll out E2e-New-Report 1 to 1 customer" })).toBeVisible()
  await expect(page.getByText("1 customer gets this item for the first time.", { exact: true })).toBeVisible()
  await expect(page.getByRole("table").getByRole("row").nth(1)).toContainText("E2e-New-Report")
  await expect(page.getByRole("table").getByRole("row").nth(1)).toContainText("UAT_AlderBuilders")
  await page.getByRole("button", { name: "Throw this draft away" }).click()
  await expect(page).toHaveURL(/\/changes$/)

  // With its last release deleted it is gone again, from its page and from the list.
  await page.goto("/catalog/item?name=E2e-New-Report&kind=PaginatedReport")
  await page.getByRole("button", { name: "Delete release 1" }).click()
  await expect(page.getByText("No such item")).toBeVisible()
  await page.goto("/catalog?kind=PaginatedReport")
  await expect(page.getByRole("table").getByRole("row").nth(1)).toBeVisible()
  await expect(page.getByRole("row", { name: /E2e-New-Report/ })).toHaveCount(0)
})

test("failed refreshes are repaired by a plan written from the findings, and the connection reports read through can be ruled", async ({ page }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Findings", exact: true }).click()
  const filter = page.getByRole("navigation", { name: "Filter findings" })
  const count = async (name: string) => Number(await filter.getByRole("link", { name }).locator("[data-numeric]").textContent())
  const critical = await count("Critical")
  expect(critical).toBeGreaterThan(0)

  // A repair is written for the kind of finding on screen.
  await page.getByRole("combobox", { name: "Filter by kind of finding" }).click()
  await page.getByRole("option", { name: "Refresh failed" }).click()
  await expect(page).toHaveURL(/rule=refresh-failed/)
  await page.getByRole("button", { name: "Plan a repair" }).click()
  await expect(page.getByRole("heading", { name: /^Repair \d+ findings? across \d+ customers?$/ })).toBeVisible()
  const steps = page.getByRole("table").getByRole("row")
  await expect(steps).toHaveCount(critical + 1)
  await expect(steps.nth(1)).toContainText("Start a refresh of semantic model")
  await expect(page.getByText("It removes nothing.")).toBeVisible()

  await page.getByRole("button", { name: "Apply plan" }).click()
  await page.getByRole("dialog").getByRole("button", { name: "Apply", exact: true }).click()
  await expect(page.locator("header").locator('[data-status="succeeded"]')).toBeVisible({ timeout: 30_000 })

  // The import that follows finds the refreshes completed, so nothing critical is left.
  await expect(async () => {
    await page.goto("/findings")
    await expect(filter.getByRole("link", { name: "Critical" }).locator("[data-numeric]")).toHaveText("0", { timeout: 2_000 })
  }).toPass({ timeout: 30_000 })

  // A finding that needs a person cannot be planned away, and the page says so.
  await page.goto("/findings?rule=no-reports")
  await page.getByRole("button", { name: "Plan a repair" }).click()
  await expect(page.getByText("\"No reports\" cannot be repaired by a plan. It needs a person.")).toBeVisible()

  // Which connection each kind of item reads through is worked out, and can be ruled and handed back.
  await page.getByRole("link", { name: "Connections", exact: true }).click()
  await expect(page.getByRole("heading", { name: "Which connection reports read through" })).toBeVisible()
  await expect(page.getByText("Worked out: -Warehouse.")).toBeVisible()
  await expect(page.getByText("Worked out: -Reports.")).toBeVisible()
  await page.getByRole("combobox", { name: "Paginated reports" }).click()
  await page.getByRole("option", { name: "-Warehouse (Sql)" }).click()
  await expect(page.getByText("Your ruling.")).toBeVisible()
  await page.getByRole("combobox", { name: "Paginated reports" }).click()
  await page.getByRole("option", { name: "Work it out" }).click()
  await expect(page.getByText("Worked out: -Reports.")).toBeVisible()
  await expectNoSpill(page)
})

test("an owner adds a viewer, who can read and change nothing, and every attempt is in the audit log", async ({ page, browser }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Team", exact: true }).click()
  await expect(page).toHaveURL(/\/team$/)
  const people = page.getByRole("table").getByRole("row")
  await expect(people).toHaveCount(2)
  await expect(people.nth(1)).toContainText("You.")

  // Adding someone needs an address and, without single sign-on, a first password.
  await page.getByRole("button", { name: "Add this person" }).click()
  await expect(page.getByText("Enter an email address")).toBeVisible()
  await expect(page.getByText(/Give a first password/)).toBeVisible()
  await page.getByLabel("Email").fill("viewer@e2e.test")
  await page.getByRole("combobox", { name: "Role", exact: true }).click()
  await page.getByRole("option", { name: "Viewer" }).click()
  await expect(page.getByText("Reads everything and changes nothing.").first()).toBeVisible()
  await page.getByLabel("First password", { exact: true }).fill("a viewer's passphrase")
  await page.getByRole("button", { name: "Add this person" }).click()
  await expect(people).toHaveCount(3)
  await expect(people.nth(2)).toContainText("viewer@e2e.test")
  await expectNoSpill(page)

  // The viewer, in a browser of their own.
  const context = await browser.newContext()
  const theirs = await context.newPage()
  await theirs.goto("/sign-in")
  await theirs.getByLabel("Email").fill("viewer@e2e.test")
  await theirs.getByLabel("Password", { exact: true }).fill("a viewer's passphrase")
  await theirs.getByRole("button", { name: "Sign in" }).click()
  await expect(theirs.getByRole("button", { name: "Sign out" }).first()).toBeVisible()
  await expect(theirs.getByText("Viewer", { exact: true }).first()).toBeVisible()
  // They see the fleet, and for them the Team screen is only their own account.
  await expect(theirs.getByRole("group", { name: /^Fleet, \d+ customers$/ })).toBeVisible()
  await expect(theirs.getByRole("link", { name: "Team", exact: true })).toHaveCount(0)
  await theirs.getByRole("link", { name: "Account", exact: true }).click()
  await expect(theirs.getByRole("heading", { name: "Your password" })).toBeVisible()
  await expect(theirs.getByRole("heading", { name: "People" })).toHaveCount(0)

  // Trying to change something is refused by the server, and they are told why nothing happened.
  await theirs.getByRole("link", { name: "Findings", exact: true }).click()
  await theirs.getByRole("button", { name: /^Dismiss: / }).first().click()
  await expect(theirs.getByText("Your role does not allow that")).toBeVisible()
  await context.close()

  // The owner sees who was added, who signed in, and what was refused.
  await page.getByRole("link", { name: "Audit", exact: true }).click()
  await expect(page).toHaveURL(/\/audit$/)
  const log = page.getByRole("table").getByRole("row")
  await expect(log.nth(1)).toContainText("viewer@e2e.test")
  await expect(log.nth(1)).toContainText("Dismisses a finding, or brings it back.")
  await expect(log.nth(1)).toContainText("Not allowed")
  await page.getByRole("link", { name: "Refused only" }).click()
  await expect(page).toHaveURL(/failed=true/)
  await expect(page.getByRole("table").locator('[data-status="succeeded"]')).toHaveCount(0)
  await expectNoSpill(page)

  // Removing them ends it.
  await page.getByRole("link", { name: "Team", exact: true }).click()
  await page.getByRole("button", { name: "Remove viewer@e2e.test" }).click()
  await expect(people).toHaveCount(2)
})

test("plans that remove something wait for a second person, who approves them on the plan's page", async ({ page, browser }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Team", exact: true }).click()

  // With only the owner able to change things, the choice says what it would mean.
  await page.getByRole("radio", { name: /Plans that remove something/ }).check()
  await expect(page.getByText(/Only one person here may change things/)).toBeVisible()
  await page.getByRole("button", { name: "Save", exact: true }).click()
  await page.getByLabel("Email").fill("second@e2e.test")
  await page.getByRole("combobox", { name: "Role", exact: true }).click()
  await page.getByRole("option", { name: "Operator" }).click()
  await page.getByLabel("First password", { exact: true }).fill("a second person's passphrase")
  await page.getByRole("button", { name: "Add this person" }).click()
  await expect(page.getByRole("table").getByRole("row")).toHaveCount(3)
  await expect(page.getByText(/Only one person here may change things/)).toHaveCount(0)
  await expectNoSpill(page)

  // The owner writes a plan that removes a customer. It cannot be applied yet, and its writer cannot approve it.
  await page.goto("/?q=AlderBuilders")
  await page.getByRole("link", { name: "AlderBuilders" }).click()
  await page.getByRole("button", { name: "Plan offboarding" }).click()
  await expect(page.getByRole("heading", { name: "Waiting for a second person" })).toBeVisible()
  await expect(page.getByText(/It removes something \(\d+ steps\)/)).toBeVisible()
  await expect(page.getByText("You wrote it, so someone else on the team approves it here.", { exact: false })).toBeVisible()
  await expect(page.getByRole("button", { name: "Apply plan" })).toBeDisabled()
  await expect(page.getByRole("button", { name: "Approve this plan" })).toHaveCount(0)
  await expectNoSpill(page)
  const planUrl = page.url()

  // The second person, in a browser of their own, approves it.
  const context = await browser.newContext()
  const theirs = await context.newPage()
  await theirs.goto("/sign-in")
  await theirs.getByLabel("Email").fill("second@e2e.test")
  await theirs.getByLabel("Password", { exact: true }).fill("a second person's passphrase")
  await theirs.getByRole("button", { name: "Sign in" }).click()
  await expect(theirs.getByRole("button", { name: "Sign out" }).first()).toBeVisible()
  await theirs.goto(planUrl)
  await expect(theirs.getByText("owner@e2e.test wrote it.", { exact: false })).toBeVisible()
  await theirs.getByRole("button", { name: "Approve this plan" }).click()
  await expect(theirs.getByText(/Approved by second@e2e\.test/)).toBeVisible()
  await context.close()

  // Now the owner may apply it. It is thrown away instead, and the choice set back.
  await page.reload()
  await expect(page.getByText(/Approved by second@e2e\.test/)).toBeVisible()
  await expect(page.getByRole("button", { name: "Apply plan" })).toBeEnabled()
  await page.getByRole("button", { name: "Throw this draft away" }).click()
  await expect(page).toHaveURL(/\/changes$/)
  await page.getByRole("link", { name: "Team", exact: true }).click()
  await page.getByRole("radio", { name: /No plan/ }).check()
  await page.getByRole("button", { name: "Save", exact: true }).click()
  await page.getByRole("button", { name: "Remove second@e2e.test" }).click()
  await expect(page.getByRole("table").getByRole("row")).toHaveCount(2)
})

test("an owner creates a key, another system uses it on the host API, and revoking it shuts it out", async ({ page, playwright }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Integrations", exact: true }).click()
  await expect(page).toHaveURL(/\/integrations$/)
  await expect(page.getByText("No keys yet")).toBeVisible()

  await page.getByRole("button", { name: "Create the key" }).click()
  await expect(page.getByText(/Say what the key is for/)).toBeVisible()
  await page.getByLabel("What it is for").fill("The customer portal")
  await page.getByRole("button", { name: "Create the key" }).click()

  // The key is shown once, and afterwards only its first characters are.
  await expect(page.getByText("Copy the key for “The customer portal” now")).toBeVisible()
  const key = (await page.locator("code").filter({ hasText: /^pbiops_/ }).textContent())!
  expect(key).toMatch(/^pbiops_[0-9a-f]{64}$/)
  await page.getByRole("button", { name: "I have stored it" }).click()
  await expect(page.getByText(key)).toHaveCount(0)
  const keys = page.getByRole("table").getByRole("row")
  await expect(keys).toHaveCount(2)
  await expect(keys.nth(1)).toContainText(key.slice(0, 11))
  await expect(keys.nth(1)).toContainText("Never")
  await expectNoSpill(page)

  // Another system, with no session of its own, only the key.
  const portal = await playwright.request.newContext({ baseURL: new URL(page.url()).origin, extraHTTPHeaders: { Authorization: `Bearer ${key}` } })
  const customers = await portal.get("/api/v1/customers")
  expect(customers.status()).toBe(200)
  const first = (await customers.json())[0]
  const detail = await (await portal.get(`/api/v1/customers/${first.key}`)).json()
  expect(detail.reports.length).toBeGreaterThan(0)
  const token = await portal.post(`/api/v1/customers/${first.key}/reports/${detail.reports[0].id}/embed-token`, { data: {} })
  expect(token.status()).toBe(200)
  expect((await token.json()).token).toMatch(/^simulated\./)
  // The key opens the host API and nothing else.
  expect((await portal.get("/api/customers")).status()).toBe(401)
  expect((await portal.post("/api/v1/imports")).status()).toBe(403)
  // A key that only reads sees the packs and which a customer has, and cannot say who has one.
  expect((await portal.get("/api/v1/packs")).status()).toBe(200)
  expect((await (await portal.get(`/api/v1/customers/${first.key}/packs`)).json()).exists).toBe(true)
  expect((await portal.put(`/api/v1/customers/${first.key}/packs`, { data: { packs: [] } })).status()).toBe(403)

  await page.reload()
  await expect(keys.nth(1)).not.toContainText("Never")
  await keys.nth(1).getByRole("button", { name: "Revoke the key for The customer portal" }).click()
  await expect(page.getByText("No keys yet")).toBeVisible()
  expect((await portal.get("/api/v1/customers")).status()).toBe(401)
  await portal.dispose()
})

test("expected customers are compared with the fleet, and a webhook is added, tested and removed", async ({ page }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Integrations", exact: true }).click()

  // One customer that Power BI does not have. Everyone it does have is now unexpected.
  await page.getByLabel("One customer a line").fill("E2ePromised, crm-42")
  await page.getByRole("button", { name: "Save the list" }).click()
  await expect(page.getByText(/1 expected\.\s+1 not found in Power BI, 60 in Power BI and not\s+expected\./)).toBeVisible()
  await page.getByRole("link", { name: "See them as findings" }).click()
  await expect(page).toHaveURL(/rule=expected-missing/)
  const rows = page.getByRole("table").getByRole("row")
  await expect(rows).toHaveCount(2)
  await expect(rows.nth(1)).toContainText("E2ePromised")
  await expect(rows.nth(1)).toContainText("Expected customer")

  // The finding leads to onboarding, with the name filled in.
  await rows.nth(1).getByRole("link", { name: "Plan onboarding" }).click()
  await expect(page).toHaveURL(/\/changes\/onboard\?name=E2ePromised/)
  await expect(page.getByLabel("Customer name")).toHaveValue("E2ePromised")
  await expect(page.getByText("UAT_E2ePromised", { exact: true })).toBeVisible()

  // An empty list turns the comparison off again.
  await page.getByRole("link", { name: "Integrations", exact: true }).click()
  await page.getByLabel("One customer a line").fill("")
  await page.getByRole("button", { name: "Save the list" }).click()
  await expect(page.getByText(/1 expected\./)).toHaveCount(0)

  // A webhook: only https, the secret is shown once, and a test delivery is on record with how it went.
  await page.getByLabel("Address").fill("http://portal.e2e.test/hook")
  await page.getByRole("button", { name: "Add the webhook" }).click()
  await expect(page.getByText("The address must start with https://.")).toBeVisible()
  await page.getByLabel("Address").fill("https://portal.e2e.test/hook")
  await page.getByRole("checkbox", { name: /A plan stopped/ }).check()
  await page.getByRole("button", { name: "Add the webhook" }).click()
  await expect(page.getByText("Copy the signing secret now")).toBeVisible()
  await expect(page.locator("code").filter({ hasText: /^whsec_[0-9a-f]{64}$/ })).toBeVisible()
  await page.getByRole("button", { name: "I have stored it" }).click()
  await expect(page.getByText("plan.finished", { exact: true }).first()).toBeVisible()
  await expect(page.getByText("Nothing has been sent to it yet.")).toBeVisible()

  // Nothing listens at that address, so the test fails, and says so instead of pretending.
  await page.getByRole("button", { name: "Send a test to https://portal.e2e.test/hook" }).click()
  await expect(page.getByText(/Failed, next try/)).toBeVisible({ timeout: 20_000 })
  await expect(page.getByText("It could not be reached.")).toBeVisible()

  await page.getByRole("button", { name: "Remove the webhook to https://portal.e2e.test/hook" }).click()
  await expect(page.getByText("No webhooks yet")).toBeVisible()
})

test("subscriptions people set up in Power BI are listed, those that need a look first", async ({ page }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Subscriptions", exact: true }).click()
  await expect(page.getByRole("heading", { level: 1, name: "Subscriptions" })).toBeVisible()
  await expect(page.getByText(/^Read for \d+ of \d+ (person|people), last on/)).toBeVisible()

  // The demo operator emails a statement to about one customer in four; each row says what it sends and links to Power BI.
  const every = page.getByRole("region", { name: "Every subscription" })
  await expect(every.getByRole("row").nth(1)).toContainText("Demo Operator")
  await expect(every.getByRole("link", { name: /in Power BI, where its subscriptions are managed/ }).first()).toHaveAttribute("href", /\/rdlreports\//)
  await expect(page.getByRole("region", { name: "Subscriptions that need a look" })).toBeVisible()
  await expectNoSpill(page)
})

test("an alert is added for people by email, tested without a mail server, changed and removed", async ({ page }) => {
  await signIn(page)
  await page.getByRole("link", { name: "Alerts", exact: true }).click()
  await expect(page.getByText("No alerts yet")).toBeVisible()
  await expect(page.getByText("No mail server is configured, so email alerts send nothing.", { exact: false })).toBeVisible()

  // Only an address Teams gives out is taken for a Teams channel.
  await page.getByLabel("Name").fill("Reporting team")
  await page.getByLabel("Teams address").fill("https://hooks.e2e.test/teams")
  await page.getByRole("button", { name: "Add the alert" }).click()
  await expect(page.getByText(/That is not an address Teams gives out\./)).toBeVisible()

  // By email instead, about everything, which is ticked to start with.
  await page.getByRole("radio", { name: /People, by email/ }).check()
  await page.getByLabel("Email addresses").fill("lead@e2e.test")
  await page.getByRole("button", { name: "Add the alert" }).click()
  const alerts = page.getByRole("listitem").filter({ hasText: "Email to lead@e2e.test" })
  await expect(alerts).toContainText("Email to lead@e2e.test")
  await expect(alerts).toContainText("Everything that goes wrong")
  await expect(alerts).toContainText("Nothing has been sent yet.")
  await expectNoSpill(page)

  // No mail server is set up here, so the test fails and says why instead of pretending.
  await page.getByRole("button", { name: "Send a test to Reporting team" }).click()
  await expect(alerts.getByText(/Failed, next try/)).toBeVisible({ timeout: 20_000 })
  await expect(alerts.getByText("No mail server is configured.", { exact: false })).toBeVisible()
  await expect(alerts).toContainText("A test from PBI-Ops")
  await expectNoSpill(page)

  // It is changed to hear only about failures.
  await page.getByRole("button", { name: "Change Reporting team" }).click()
  await alerts.getByRole("checkbox", { name: /Customers that drift/ }).uncheck()
  await alerts.getByRole("button", { name: "Save the alert" }).click()
  await expect(alerts).toContainText("Failed refreshes, Data older than promised, Failed imports, Failed plans")

  await page.getByRole("button", { name: "Remove Reporting team" }).click()
  await expect(page.getByText("No alerts yet")).toBeVisible()
})

test("a report a customer built for itself is made standard, and a rollout of it is offered", async ({ page }) => {
  await signIn(page)

  // A customer that built a report of its own: one that no rule or pack names.
  type Customer = { id: string; name: string }
  type Detail = { reports: { id: string; name: string; workspaceId: string; expected: boolean }[] }
  const customers = (await (await page.request.get("/api/customers")).json()) as Customer[]
  let found: { customer: Customer; report: Detail["reports"][number] } | undefined
  for (const customer of customers) {
    const detail = (await (await page.request.get(`/api/customers/${customer.id}`)).json()) as Detail
    const report = detail.reports.find((x) => x.name.startsWith("Own-") && !x.expected)
    if (report) {
      found = { customer, report }
      break
    }
  }
  if (!found) throw new Error("The demo fleet should have a customer with a report of its own.")

  await page.goto(`/customers/${found.customer.id}`)
  await page.getByRole("link", { name: `Make ${found.report.name} standard` }).click()
  await expect(page.getByRole("heading", { name: `Make ${found.report.name} standard` })).toBeVisible()
  await expect(page.getByText("A new standard item. Only this customer has it so far.")).toBeVisible()
  await expect(page.getByText(/PBI-Ops fetches its definition from Power BI\./)).toBeVisible()
  await expectNoSpill(page)

  await page.getByRole("button", { name: "Make it standard" }).click()
  await expect(page.getByText(`${found.report.name} is standard now`)).toBeVisible()
  await expect(page.getByText(`${found.customer.name}'s own copy stays where it is.`, { exact: false })).toBeVisible()
  await page.getByRole("link", { name: "Roll it out" }).click()
  await expect(page).toHaveURL(/\/changes\/rollout\?release=/)

  // The catalog item says where it came from. Removed again, so the fleet is as it was for what follows.
  const release = new URL(page.url()).searchParams.get("release")
  await page.goto(`/catalog/item?name=${encodeURIComponent(found.report.name)}&kind=PaginatedReport`)
  await expect(page.getByText(`Promoted from ${found.customer.name}: ${found.report.name}`)).toBeVisible()
  expect((await page.request.delete(`/api/releases/${release}`)).ok()).toBe(true)
  expect(
    (await page.request.put("/api/catalog/decision", { data: { name: found.report.name, kind: "PaginatedReport", isStandard: null } })).ok()
  ).toBe(true)
})

test("a connection to a real tenant says what it may do, and an owner can change that and how it signs in", async ({ page }) => {
  // The installation under test holds the demo fleet. A real tenant is stood in for by rewriting what the
  // server says about the connection, so the screens that only a real one gets can be walked without one.
  await signIn(page)
  let mode = "ReadWrite"
  const asReal = async (response: { json: () => Promise<unknown> }) => {
    const body = (await response.json()) as { connection?: Record<string, unknown> } & Record<string, unknown>
    const real = { kind: "AzureCli", displayName: "Power BI", account: "operator@example.test", mode, effectiveMode: mode, serverLimit: null }
    return body.connection ? { connection: { ...body.connection, ...real } } : { ...body, ...real }
  }
  await page.route("**/api/connection", async (route) => {
    if (route.request().method() !== "GET") return route.continue()
    await route.fulfill({ json: await asReal(await route.fetch()) })
  })
  await page.route("**/api/connection/mode", async (route) => {
    mode = (route.request().postDataJSON() as { mode: string }).mode
    const current = await page.request.get("/api/connection")
    await route.fulfill({ json: ((await asReal(current)) as { connection: unknown }).connection })
  })
  await page.route("**/api/connection/azure-cli", (route) => route.fulfill({ json: { available: false, account: null, detail: "No Azure CLI sign-in was found." } }))
  await page.route("**/api/connection/sign-in", (route) =>
    route.fulfill({
      status: 409,
      contentType: "application/problem+json",
      json: { title: "That identity belongs to another tenant.", detail: "Disconnect to connect another tenant.", status: 409 },
    })
  )

  await page.goto("/system")
  await expect(page.getByText("Signed in as operator@example.test. Can change what is in scope, by applying a plan.")).toBeVisible()
  const choice = page.getByRole("radio", { name: /^Read and change/ })
  await expect(choice).toBeChecked()
  await expect(page.getByRole("button", { name: "Save" })).toBeDisabled()
  await expect(page.getByText("This is how it is set now.")).toBeVisible()

  // Narrowing it is one choice and one click, and the page says so at once.
  await page.getByRole("radio", { name: /^Read only/ }).check()
  await expect(page.getByText("Not saved yet.")).toBeVisible()
  await page.getByRole("button", { name: "Save" }).click()
  await expect(page.getByText("Signed in as operator@example.test. Read-only.")).toBeVisible()
  await expect(page.getByRole("radio", { name: /^Read only/ })).toBeChecked()
  await expect(page.getByRole("button", { name: "Save" })).toBeDisabled()

  // Signing in another way asks for the three values, and a refusal is shown where it was asked.
  await page.getByRole("button", { name: "Change sign-in" }).click()
  const dialog = page.getByRole("dialog")
  await expect(dialog.getByRole("heading", { name: "Change how PBI-Ops signs in" })).toBeVisible()
  await dialog.getByLabel("Directory (tenant) ID").fill("11111111-2222-4333-8444-555555555555")
  await dialog.getByLabel("Application (client) ID").fill("66666666-7777-4888-8999-000000000000")
  await dialog.getByLabel("Client secret").fill("a-made-up-secret-value")
  await dialog.getByRole("button", { name: "Sign in as this service principal" }).click()
  await expect(dialog.getByRole("alert")).toContainText("That identity belongs to another tenant.")
  await page.keyboard.press("Escape")

  // The same choice is offered where the scope is chosen during setup.
  mode = "ReadWrite"
  await page.goto("/setup/scope")
  await expect(page.getByRole("group", { name: "What PBI-Ops may do there" })).toBeVisible()
  await expect(page.getByRole("radio", { name: /^Read and change/ })).toBeChecked()
  await expect(page.getByRole("radio", { name: /^Change only what PBI-Ops creates/ })).toBeVisible()
})

test("before a plan is applied to a real tenant its rights can be checked, and the answer never blocks applying", async ({ page }) => {
  await signIn(page)

  // A draft to look at. It changes nothing, and is thrown away at the end.
  const options = await (await page.request.get("/api/plans/options")).json()
  const created = await page.request.post("/api/plans", {
    data: {
      kind: "Onboard",
      onboard: { name: "Rightsco", capacityId: options.capacities[0].id, prefix: options.prefixes[0] ?? null, withConnections: false, access: [] },
    },
  })
  expect(created.status(), await created.text()).toBe(201)
  const planId: string = (await created.json()).plan.id

  // In the demo fleet there is nothing to lack, so the check is not offered there.
  await page.goto(`/changes/${planId}`)
  await expect(page.getByRole("button", { name: "Apply plan" })).toBeVisible()
  await expect(page.getByRole("button", { name: "Check rights" })).toHaveCount(0)

  // The installation under test holds the demo fleet. A real tenant is stood in for by rewriting what the
  // server says about the plan: that applying it would change Power BI itself.
  await page.route(`**/api/plans/${planId}`, async (route) => {
    if (route.request().method() !== "GET") return route.continue()
    const body = await (await route.fetch()).json()
    await route.fulfill({ json: { ...body, real: true } })
  })
  await page.reload()

  // First the server's own answer, unaltered. For the demo fleet that is "nothing is lacking", one line for each right.
  await page.getByRole("button", { name: "Check rights" }).click()
  await expect(page.getByRole("heading", { name: "Rights" })).toBeVisible()
  await expect(page.getByText("Everything this plan needs is in place.")).toBeVisible()
  const lines = page.getByRole("region", { name: "Rights" }).getByRole("listitem")
  await expect(lines).toHaveCount(2)
  await expect(lines.nth(0)).toContainText("The tenant. Create 1 workspace.")
  await expect(lines.nth(1)).toContainText("Put 1 workspace on it.")
  await expect(lines.filter({ hasText: "In place" })).toHaveCount(2)

  // Then what a real tenant can answer, which the demo fleet never does: one right missing, one that
  // cannot be told from outside, one in place. This part proves how an answer is drawn, not how it is worked out.
  await page.route(`**/api/plans/${planId}/rights`, (route) =>
    route.fulfill({
      json: {
        checkedAs: "operator@example.test",
        checkedAt: new Date().toISOString(),
        checks: [
          {
            subject: "Capacity main",
            what: "Put 1 workspace on it",
            status: "Missing",
            detail: "It can see this capacity and has no rights on it. Putting a workspace on a capacity needs admin rights or assign permissions on it.",
          },
          {
            subject: "The tenant",
            what: "Create 1 workspace",
            status: "Unknown",
            detail: "Whether this account may create workspaces is a tenant setting, which cannot be read from outside.",
          },
          {
            subject: "76 workspaces",
            what: "Publish, delete or refresh content",
            status: "Ok",
            detail: "As of the last import it is listed as Admin. They are ACME-PROD-Alder, ACME-PROD-Birch, ACME-PROD-Cedar and 73 more.",
          },
        ],
      },
    })
  )
  await page.getByRole("button", { name: "Check rights again" }).click()
  await expect(page.getByText("1 right is missing. The steps that need it would fail.")).toBeVisible()
  await expect(page.getByText("for operator@example.test")).toBeVisible()
  await expect(lines).toHaveCount(3)
  await expect(lines.nth(0)).toContainText("Missing")
  await expect(lines.nth(0)).toContainText("Capacity main. Put 1 workspace on it.")
  await expect(lines.nth(1)).toContainText("Cannot tell")
  await expect(lines.nth(2)).toContainText("In place")
  await expect(lines.nth(2)).toContainText("ACME-PROD-Cedar and 73 more.")
  await expect(page.getByText(/"Cannot tell" means PBI-Ops cannot read it from outside\. It does not mean the right is missing\./)).toBeVisible()

  // A missing right is said, and applying is still the operator's call.
  await expect(page.getByRole("button", { name: "Apply plan" })).toBeEnabled()

  // At a phone's width the list stacks and nothing runs off the page.
  await page.setViewportSize({ width: 390, height: 844 })
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0)
  await page.setViewportSize({ width: 1280, height: 720 })

  await page.unrouteAll()
  expect((await page.request.delete(`/api/plans/${planId}`)).ok()).toBeTruthy()
})

test("the tenant is named and can be renamed, and adding another tenant starts at the connect step", async ({ page }) => {
  await signIn(page)

  // With one tenant the owner still sees which it is, and the way to add another.
  const switcher = page.getByRole("button", { name: /^Tenant: Demo fleet\. Change tenant/ })
  await expect(switcher).toBeVisible()
  await switcher.click()
  await expect(page.getByRole("menuitemradio", { name: /Demo fleet/ })).toHaveAttribute("aria-checked", "true")
  await page.getByRole("menuitem", { name: "Add a tenant" }).click()
  await expect(page).toHaveURL(/\/setup\/connect\?add=true$/)
  await expect(page.getByRole("heading", { name: "Connect another tenant" })).toBeVisible()

  // The same estate is never a tenant twice.
  await page.getByRole("button", { name: "Explore the demo fleet" }).click()
  await expect(page.getByRole("alert")).toContainText("The demo fleet is connected already.")

  // Renamed on the System page, the switcher says the new name.
  await page.goto("/system")
  await page.getByRole("button", { name: "Rename", exact: true }).click()
  await page.getByLabel("Tenant name").fill("E2e demo")
  await page.getByRole("button", { name: "Save", exact: true }).click()
  await expect(page.getByRole("button", { name: /^Tenant: E2e demo\. Change tenant/ })).toBeVisible()
  await page.getByRole("button", { name: "Rename", exact: true }).click()
  await page.getByLabel("Tenant name").fill("Demo fleet")
  await page.getByRole("button", { name: "Save", exact: true }).click()
  await expect(page.getByText("Tenant: Demo fleet")).toBeVisible()
})

test("disconnecting asks first, then returns to the connect step", async ({ page }) => {
  await signIn(page)
  await page.getByRole("link", { name: "System", exact: true }).click()

  await page.getByRole("button", { name: "Disconnect" }).click()
  await expect(page.getByRole("dialog")).toContainText("Nothing in Power BI is touched")
  await page.getByRole("button", { name: "Keep it" }).click()
  await expect(page.getByRole("heading", { name: "Connection" })).toBeVisible()

  await page.getByRole("button", { name: "Disconnect" }).click()
  await page.getByRole("dialog").getByRole("button", { name: "Disconnect" }).click()
  await expect(page).toHaveURL(/\/setup\/connect$/)
  await expect(page.getByRole("button", { name: "Explore the demo fleet" })).toBeVisible()
})

test("the styleguide opens without signing in", async ({ page }) => {
  await page.goto("/styleguide?motion=off")
  await expect(page.getByRole("heading", { name: "The PBI-Ops design system." })).toBeVisible()
})
