import { expect, type Page, test } from "@playwright/test"
import { SETUP_CODE } from "../playwright.config"

/*
 * Starting from nothing: the demo's empty capacity is the only thing in scope, so there is no
 * workspace to read a pattern from and no customer to copy. Setup has to reach its end all the
 * same, and the first customer is made from what the operator states.
 *
 * It runs after the first-run journey on the same installation, and also on its own: it creates
 * the owner when there is none, and disconnects whatever is connected before it starts.
 */
const OWNER = { email: "owner@e2e.test", password: "a long test passphrase" }

test.describe.configure({ mode: "serial" })

async function signedIn(page: Page) {
  await page.goto("/sign-in")
  if (/\/setup$/.test(page.url())) {
    await page.getByLabel("Setup code").fill(SETUP_CODE)
    await page.getByLabel("Email").fill(OWNER.email)
    await page.getByLabel("Password", { exact: true }).fill(OWNER.password)
    await page.getByRole("button", { name: "Create owner account" }).click()
    await expect(page).toHaveURL(/\/setup\/connect$/)
    return
  }
  await page.getByLabel("Email").fill(OWNER.email)
  await page.getByLabel("Password", { exact: true }).fill(OWNER.password)
  await page.getByRole("button", { name: "Sign in" }).click()
  await expect(page.getByRole("button", { name: "Sign out" }).first()).toBeVisible()
}

/** Nothing on the page may be wider than the page: at a phone's width that is how text gets cut off. */
async function expectFitsNarrow(page: Page) {
  const size = page.viewportSize()!
  await page.setViewportSize({ width: 390, height: 844 })
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow, "the page scrolls sideways at 390px").toBeLessThanOrEqual(0)
  await page.setViewportSize(size)
}

test("an empty capacity is put in scope, and importing it says that finding nothing is fine", async ({ page }) => {
  await signedIn(page)
  const connected = await page.request.get("/api/connection")
  if ((await connected.json()).connection) expect((await page.request.delete("/api/connection")).ok()).toBeTruthy()

  await page.goto("/setup/connect")
  await page.getByRole("button", { name: "Explore the demo fleet" }).click()
  await expect(page).toHaveURL(/\/setup\/scope$/)

  // The empty capacity is offered like any other, and says what it holds.
  const empty = page.getByRole("listitem").filter({ hasText: "demo-empty" })
  await expect(empty).toContainText("0 workspaces")
  await page.getByLabel(/demo-empty/).check()
  await page.getByRole("button", { name: "Read 1 capacity" }).click()

  await expect(page).toHaveURL(/\/setup\/import$/)
  await page.getByRole("button", { name: "Start the import" }).click()
  await expect(page.locator('[data-status="succeeded"]').filter({ hasText: "Imported" })).toBeVisible({ timeout: 30_000 })
  await expect(page.getByText("Nothing is there yet, and that is fine")).toBeVisible()
  await expect(page.getByText("This capacity holds no workspace.")).toBeVisible()
  // Every part of the import ran and found nothing; none of them failed or was skipped.
  await expect(page.getByRole("list", { name: "Import steps" }).locator('[data-status="succeeded"]')).toHaveCount(7)
  await expect(page.getByRole("link", { name: "Review your customers" })).toHaveCount(0)
  await expectFitsNarrow(page)

  // Leaving here, the System page says what is true: connected, nothing there yet, and what comes next.
  await page.goto("/")
  await expect(page).toHaveURL(/\/system$/)
  await expect(page.getByText(/the capacities in scope hold no workspace yet\. Say how your workspaces should be named/)).toBeVisible()
  await expect(page.getByText("Needs a naming rule")).toBeVisible()
  await expect(page.getByText("Needs a review")).toHaveCount(0)
  await expect(page.getByText(/Review the customers PBI-Ops found/)).toHaveCount(0)

  await page.getByRole("link", { name: "Name your workspaces" }).click()
  await expect(page).toHaveURL(/\/setup\/customers$/)
})

test("with no workspace to read a pattern from, the naming rule is written by hand and previewed as it is typed", async ({ page }) => {
  await signedIn(page)
  await page.goto("/setup/customers")

  await expect(page.getByRole("heading", { name: "Name your workspaces" })).toBeVisible()
  // Nothing was detected, so nothing claims to have been.
  await expect(page.getByText(/worked out who your customers are/)).toHaveCount(0)
  await expect(page.getByText("Not matched")).toHaveCount(0)
  await expect(page.getByRole("heading", { name: "How names are read" })).toBeHidden()

  const names = page.getByRole("list", { name: "Workspace names for this customer" })
  await expect(names.getByRole("listitem")).toHaveText(["ContosoWorkspace"])

  await page.getByLabel("Start 1", { exact: true }).fill("E2E-PROD-")
  await page.getByLabel("Environment for start 1").fill("PROD")
  await expect(names.getByRole("listitem")).toHaveText(["E2E-PROD-ContosoWorkspace, PROD"])
  await page.getByLabel("Try a customer name").fill("Northwind")
  await expect(names.getByRole("listitem").first()).toContainText("E2E-PROD-Northwind")
  await expectFitsNarrow(page)

  await page.getByRole("button", { name: "Use this naming" }).click()

  // The fleet has nobody in it yet, and says what makes the first customer instead of showing an empty table.
  await expect(page).toHaveURL(/\/$/)
  await expect(page.getByText("No customers yet.")).toBeVisible()
  await expect(page.getByRole("heading", { name: "Build your fleet from here" })).toBeVisible()
  await expect(page.getByRole("table")).toHaveCount(0)
  await expect(page.getByText("No customer matches")).toHaveCount(0)
  const steps = page.getByRole("list").filter({ hasText: "1. Name your workspaces" }).getByRole("listitem")
  await expect(steps).toHaveCount(3)
  await expect(steps.nth(0)).toContainText("Done")
  await expect(steps.nth(0)).toContainText("E2E-PROD-Contoso")
  await expect(steps.nth(1)).toContainText("To do")
  await expect(steps.nth(2)).toContainText("To do")
  await expectFitsNarrow(page)

  // The System page does not claim customers that are not there.
  await page.getByRole("link", { name: "System", exact: true }).click()
  await expect(page.getByText(/your naming rule is set\. The capacities in scope hold no workspace yet/)).toBeVisible()
  await expect(page.getByText("Naming rule set")).toBeVisible()
  await expect(page.getByText(/customers are confirmed/i)).toHaveCount(0)
  await expectFitsNarrow(page)
  await page.getByRole("link", { name: "Build your fleet" }).click()
  await expect(page.getByRole("heading", { name: "Build your fleet from here" })).toBeVisible()
})

test("a standard set is declared with no customer in existence, by adding a report and marking it standard", async ({ page }) => {
  await signedIn(page)
  await page.goto("/")
  await page.getByRole("link", { name: "Open the catalog" }).click()

  await expect(page).toHaveURL(/\/catalog$/)
  await expect(page.getByText("No reports yet")).toBeVisible()
  await expect(page.getByText(/There is no customer yet to work that out from/)).toBeVisible()
  await page.getByRole("button", { name: "Add your first report" }).click()

  const form = page.getByRole("form", { name: "Add a report" })
  // With no fleet to work the standard set out from, a report added now is standard unless someone says otherwise.
  await expect(form.getByRole("checkbox", { name: /Make it standard/ })).toBeChecked()
  await form.getByLabel("Report file (.rdl or .pbix)").setInputFiles({
    name: "E2e-Statement.rdl",
    mimeType: "application/xml",
    buffer: Buffer.from("<Report><Body /></Report>"),
  })
  await expectFitsNarrow(page)
  await form.getByRole("button", { name: "Add to the catalog" }).click()

  await expect(page).toHaveURL(/\/catalog\/item\?/)
  await expect(page.getByRole("heading", { name: "E2e-Statement" })).toBeVisible()
  await expect(page.getByText("Standard", { exact: true })).toBeVisible()
  await expect(page.getByText("No customer has it yet", { exact: true })).toBeVisible()
  await expect(page.getByText(/each customer you onboard is given its newest release/)).toBeVisible()

  // In the list the ruling can be taken back and made again, like any other.
  await page.goto("/catalog")
  await expect(page.getByRole("heading", { name: "1 standard item. No customer has anything yet" })).toBeVisible()
  const row = page.getByRole("row", { name: /E2e-Statement/ })
  await expect(row.getByRole("switch")).toBeChecked()
  await row.getByRole("button", { name: "Your decision. Undo" }).click()
  await expect(row.getByRole("switch")).not.toBeChecked()
  await expect(row).toContainText("Uploaded, not standard")
  await row.getByRole("switch").click()
  await expect(row.getByRole("switch")).toBeChecked()

  await page.goto("/")
  const steps = page.getByRole("list").filter({ hasText: "1. Name your workspaces" }).getByRole("listitem")
  await expect(steps.nth(1)).toContainText("Done")
  await expect(steps.nth(1)).toContainText("1 standard report is ready.")
})

test("the first customer is onboarded from nothing: named by the rule, given the standard report, opened to whoever is named", async ({ page }) => {
  await signedIn(page)
  await page.goto("/")
  await page.getByRole("link", { name: "Onboard a customer" }).first().click()

  await expect(page).toHaveURL(/\/changes\/onboard$/)
  await expect(page.getByText(/This is your first customer, so there is no fleet to set it up like/)).toBeVisible()
  await page.getByLabel("Customer name").fill("Northwind")
  await expect(page.getByText("E2E-PROD-Northwind", { exact: true })).toBeVisible()

  // Nobody's access can be copied, so it is asked for. What cannot be made from nothing is said plainly.
  await expect(page.getByText(/There is no workspace yet to learn from who usually has access/)).toBeVisible()
  await expect(page.getByText(/No connection is created\. There is no customer yet to learn from how connections are made/)).toBeVisible()
  await expect(page.getByText("The 1 standard report is published to the workspace.")).toBeVisible()

  await page.getByLabel("Who, row 1").fill("not an address")
  await page.getByRole("button", { name: "Write the plan" }).click()
  await expect(page.getByText('"not an address" is not an email address. Give the address the user signs in with.')).toBeVisible()
  await page.getByLabel("Who, row 1").fill("ada@northwind.example")
  await expectFitsNarrow(page)
  await page.getByRole("button", { name: "Write the plan" }).click()

  await expect(page).toHaveURL(/\/changes\/[0-9a-f-]{36}$/)
  await expect(page.getByRole("heading", { name: "Onboard Northwind" })).toBeVisible()
  const rows = page.getByRole("table").getByRole("row")
  await expect(rows).toHaveCount(4) // the header, the workspace, the access and the report
  await expect(rows.nth(1)).toContainText("Create workspace E2E-PROD-Northwind on capacity demo-empty.")
  await expect(rows.nth(2)).toContainText("ada@northwind.example")
  await expect(rows.nth(3)).toContainText("E2e-Statement")
  await expect(page.getByText(/there is no customer yet to learn from how connections are made, and none was written down/)).toBeVisible()

  await page.getByRole("button", { name: "Apply plan" }).click()
  await page.getByRole("dialog").getByRole("button", { name: "Apply", exact: true }).click()
  await expect(page.locator("header").locator('[data-status="succeeded"]')).toBeVisible({ timeout: 30_000 })

  // The fleet was read again, and it has its first customer, with the report it was given.
  await expect(async () => {
    await page.goto("/")
    await expect(page.getByRole("link", { name: "Northwind" })).toBeVisible({ timeout: 2_000 })
  }).toPass({ timeout: 30_000 })
  await expect(page.getByText(/^1 customer\./)).toBeVisible()
  await expect(page.getByRole("heading", { name: "Build your fleet from here" })).toHaveCount(0)
  await page.getByRole("link", { name: "Northwind" }).click()
  await expect(page.getByRole("heading", { name: "Northwind" })).toBeVisible()
  await expect(page.getByText("E2e-Statement").first()).toBeVisible()

  // The next customer has someone to be set up like: the access given to the first is now the usual one.
  await page.goto("/changes/onboard")
  await expect(page.getByText(/This is your first customer/)).toHaveCount(0)
  await expect(page.getByRole("checkbox", { name: /ada@northwind\.example/ })).toBeChecked()
})

test("how connections are made is written down, a gateway is put in scope, and the next customer gets its connection", async ({ page }) => {
  await signedIn(page)
  await page.goto("/connections")
  await expect(page.getByRole("heading", { name: "How connections are made" })).toBeVisible()
  await expect(page.getByText(/Until something is written down or learned, onboarding a customer makes no connection/)).toBeVisible()
  await expect(page.getByText(/no gateway is in scope yet/)).toBeVisible()

  // A connection is made on a gateway, and nothing reads through one yet, so an owner chooses it.
  await page.getByRole("button", { name: "Choose gateways" }).click()
  const choice = page.getByRole("dialog")
  await expect(choice.getByRole("checkbox")).toHaveCount(3)
  await choice.getByRole("checkbox", { name: /demo-gateway-uat/ }).check()
  await choice.getByRole("button", { name: "Save" }).click()
  await expect(page.getByText("Chosen here")).toBeVisible()

  // What is written down is checked, and the name it gives is shown as it is typed.
  await page.getByRole("button", { name: "Write down a way" }).click()
  await page.getByLabel("The connection's name ends with").fill("-Pg")
  await expect(page.getByText("E2E-PROD-Contoso-Pg", { exact: true })).toBeVisible()
  await page.getByLabel("Points at").fill("db.example.test")
  await page.getByRole("button", { name: "Save" }).click()
  await expect(page.getByRole("alert")).toContainText("Give a server and a database")
  await page.getByLabel("Points at").fill("db.example.test;{customer:lower}")
  await expectFitsNarrow(page)
  await page.getByRole("button", { name: "Save" }).click()
  await expect(page.getByText("Written down")).toBeVisible()
  await expect(page.getByText("PostgreSql on demo-gateway-uat")).toBeVisible()
  await expectFitsNarrow(page)

  // The onboarding form follows it: the next customer's connection, named and pointed for that customer.
  await page.goto("/changes/onboard")
  await page.getByLabel("Customer name").fill("Fabrikam")
  await expect(page.getByRole("checkbox", { name: /Create this customer's connections/ })).toBeChecked()
  await expect(page.getByLabel(/E2E-PROD-Fabrikam-Pg/)).toHaveValue("db.example.test;fabrikam")
  await page.getByRole("button", { name: "Write the plan" }).click()
  await expect(page.getByRole("heading", { name: "Onboard Fabrikam" })).toBeVisible()
  await expect(page.getByRole("table")).toContainText(
    "Create connection E2E-PROD-Fabrikam-Pg (PostgreSql) on gateway demo-gateway-uat, pointing at db.example.test;fabrikam."
  )

  // In a real tenant the gateway wants a credential for the new connection. The demo takes none, so a real
  // one is stood in for by adding to what the server says about this plan; what is sent on Apply is read back.
  let sent: { confirm?: string; credentials?: { connectionName: string; username: string; password: string }[] } | null = null
  await page.route(/\/api\/plans\/[0-9a-f-]{36}$/, async (route) => {
    if (route.request().method() !== "GET") return route.continue()
    const response = await route.fetch()
    const body = (await response.json()) as { plan: { status: string } }
    const waiting = body.plan.status === "Draft"
    await route.fulfill({
      response,
      json: waiting ? { ...body, real: true, confirmationText: "E2E-PROD-Fabrikam", credentialsFor: ["E2E-PROD-Fabrikam-Pg"] } : body,
    })
  })
  await page.route(/\/api\/plans\/[0-9a-f-]{36}\/apply$/, async (route) => {
    sent = route.request().postDataJSON()
    await route.continue()
  })
  await page.reload()
  await page.getByRole("button", { name: "Apply plan" }).click()
  const apply = page.getByRole("dialog")
  await expect(apply.getByText("Credential for")).toBeVisible()
  await expect(apply.getByText(/used for this run and never stored/)).toBeVisible()
  await apply.getByLabel(/^Type/).fill("E2E-PROD-Fabrikam")
  await expect(apply.getByRole("button", { name: "Apply", exact: true })).toBeDisabled()
  await apply.getByLabel("User name").fill("reporting")
  await apply.getByLabel("Password", { exact: true }).fill("a made-up password")
  await expectFitsNarrow(page)
  await apply.getByRole("button", { name: "Apply", exact: true }).click()
  await expect(page.locator("header").locator('[data-status="succeeded"]')).toBeVisible({ timeout: 30_000 })
  expect(sent).toEqual({
    confirm: "E2E-PROD-Fabrikam",
    credentials: [{ connectionName: "E2E-PROD-Fabrikam-Pg", username: "reporting", password: "a made-up password" }],
  })

  // The import that follows finds the connection on the gateway that was chosen, under its customer.
  await expect(async () => {
    await page.goto("/connections?q=Fabrikam")
    await expect(page.getByRole("table").getByText("E2E-PROD-Fabrikam-Pg")).toBeVisible({ timeout: 2_000 })
  }).toPass({ timeout: 30_000 })
  await expect(page.getByRole("table").getByRole("link", { name: "Fabrikam" })).toBeVisible()

})

test("a second environment is added, a customer is set up in it, and a release goes to one and is promoted to the next", async ({ page }) => {
  await signedIn(page)

  /** Applies a plan through the API and waits for it, and for the import that follows, to finish. */
  const applied = async (body: object) => {
    const written = await page.request.post("/api/plans", { data: body })
    expect(written.ok(), await written.text()).toBeTruthy()
    const id = (await written.json()).plan.id as string
    expect((await page.request.post(`/api/plans/${id}/apply`)).ok()).toBeTruthy()
    await expect(async () => expect((await (await page.request.get(`/api/plans/${id}`)).json()).plan.status).toBe("Succeeded")).toPass({ timeout: 30_000 })
    await page.waitForTimeout(500)
    await expect(async () => expect((await (await page.request.get("/api/sync/latest")).json()).run.status).not.toBe("Running")).toPass({ timeout: 30_000 })
  }

  // The naming rule gains a start for UAT, and Northwind, which is in production, is set up there as well.
  const rule = await page.request.put("/api/customers/rule", {
    data: { prefixes: [{ text: "E2E-PROD-", environment: "PROD" }, { text: "E2E-UAT-", environment: "UAT" }] },
  })
  expect(rule.ok()).toBeTruthy()
  await applied({ kind: "Onboard", onboard: { name: "Northwind", prefix: "E2E-UAT-", withConnections: false }, customerId: null })

  // With two environments there is an order, read off their names until someone states it.
  await page.goto("/changes")
  const environments = page.getByRole("region", { name: "Environments" })
  await expect(environments.getByRole("listitem")).toHaveText([/UAT.*1 customer/, /PROD.*2 customers/])
  await expect(environments).toContainText("The order is read off their names")
  await environments.getByRole("button", { name: "Move PROD earlier" }).click()
  await expect(environments.getByRole("listitem")).toHaveText([/PROD/, /UAT/])
  await expect(environments).toContainText("You set this order.")
  await environments.getByRole("button", { name: "Move PROD later" }).click()
  await expect(environments.getByRole("listitem")).toHaveText([/UAT/, /PROD/])
  await expectFitsNarrow(page)

  // A new release of the standard report. It is nowhere yet, so there is nothing to promote.
  const uploaded = await page.request.post("/api/releases?fileName=E2e-Statement.rdl&version=2", {
    headers: { "content-type": "application/octet-stream" },
    data: Buffer.from('<Report><ReportParameters><ReportParameter Name="Year"><DataType>Integer</DataType><Nullable>true</Nullable></ReportParameter></ReportParameters><Body /></Report>'),
  })
  expect(uploaded.ok(), await uploaded.text()).toBeTruthy()
  const release = (await uploaded.json()).id as string
  await page.goto(`/catalog/release/${release}`)
  const places = page.getByRole("region", { name: "Where it is" })
  await expect(places.getByRole("listitem")).toHaveText([/UAT.*No customer is on it/, /PROD.*No customer is on it/])
  await expect(places.getByRole("link", { name: /Promote/ })).toHaveCount(0)

  // The rollout says where it goes. Production first is possible, and says what was skipped.
  await page.getByRole("link", { name: "Roll out", exact: true }).click()
  const where = page.getByRole("radiogroup", { name: "Where it goes" })
  await expect(where.getByRole("radio", { name: /UAT/ })).toBeChecked()
  await expect(page.getByText("Where it has been")).toHaveCount(0)
  await where.getByRole("radio", { name: /PROD/ }).check()
  await expect(page.getByRole("region", { name: "Checked before it goes out" })).toContainText(
    "No plan has published this release in UAT, which comes before PROD."
  )
  await expect(page.getByText("An update for 2: their copy is replaced.")).toBeVisible()
  await expectFitsNarrow(page)
  await where.getByRole("radio", { name: /UAT/ }).check()
  await expect(page.getByText("An update for 1: their copy is replaced.")).toBeVisible()
  await page.getByRole("checkbox", { name: /Wait for me after the first wave/ }).uncheck()
  await page.getByRole("button", { name: "Write the plan" }).click()

  await expect(page.getByRole("heading", { name: "Roll out E2e-Statement 2 to 1 customer in UAT" })).toBeVisible()
  await expect(page.getByRole("table").getByRole("row").nth(1)).toContainText("E2E-UAT-Northwind")
  await page.getByRole("button", { name: "Apply plan" }).click()
  await page.getByRole("dialog").getByRole("button", { name: "Apply", exact: true }).click()
  await expect(page.locator("header").locator('[data-status="succeeded"]')).toBeVisible({ timeout: 30_000 })

  // Now it has been somewhere, and the next environment is offered.
  await page.goto(`/catalog/release/${release}`)
  await expect(places.getByRole("listitem")).toHaveText([/UAT.*1 of 1 customer is on it/, /PROD.*No customer is on it/])
  await expectFitsNarrow(page)
  await places.getByRole("link", { name: "Promote to PROD" }).click()
  await expect(page).toHaveURL(/environment=PROD/)
  await expect(where.getByRole("radio", { name: /PROD/ })).toBeChecked()
  await expect(page.getByText("Where it has been")).toHaveCount(0)
  await page.getByRole("button", { name: "Write the plan" }).click()
  await expect(page.getByRole("heading", { name: "Roll out E2e-Statement 2 to 2 customers in PROD" })).toBeVisible()
  await expect(page.getByRole("table")).not.toContainText("E2E-UAT-")
  await page.getByRole("button", { name: "Throw this draft away" }).click()

  // The customer is one customer, in two environments.
  const northwind = ((await (await page.request.get("/api/customers")).json()) as { id: string; name: string }[]).find((x) => x.name === "Northwind")!
  await page.goto(`/customers/${northwind.id}`)
  await expect(page.getByRole("heading", { level: 1, name: "Northwind" })).toBeVisible()
  await expect(page.getByRole("table").first()).toContainText("E2E-UAT-Northwind")
  await expect(page.getByRole("table").first()).toContainText("E2E-PROD-Northwind")

  // Leave the installation as the first-run journey leaves it.
  expect((await page.request.delete("/api/connection")).ok()).toBeTruthy()
})
