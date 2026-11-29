import {
  Badge,
  Button,
  cn,
  motionIsOff,
  Reveal,
  StatusBadge,
  StickyStory,
  type StoryStep,
  type Wave,
  WaveTrack,
} from "@pbi-ops/ui"
import { CheckIcon, CopyIcon, EyeIcon } from "lucide-react"
import { useInView } from "motion/react"
import * as React from "react"
import { REPO_URL } from "../config"

/* -------------------------------- Lifecycle -------------------------------- */

function Frame({ children }: { children: React.ReactNode }) {
  return <div className="flex w-full max-w-lg flex-col gap-4 rounded-xl bg-surface p-6 shadow-raise">{children}</div>
}

/** A rollout that has done its first wave and waits for someone to continue. */
const PAUSED: Wave[] = [
  { label: "First", size: 5, done: 5, state: "done" },
  { label: "Second", size: 200, done: 0, state: "gate" },
  { label: "Third", size: 200, done: 0, state: "pending" },
  { label: "Last", size: 84, done: 0, state: "pending" },
]

const STORY: StoryStep[] = [
  {
    id: "observe",
    title: "Observe",
    field: "blue",
    body: "Connect your Power BI and import what is already there, or start on an empty capacity. Importing only reads: nothing is deleted, nothing is recreated. A naming rule you confirm turns workspaces into customers.",
    visual: (
      <Frame>
        <div className="flex items-center justify-between gap-3">
          <h4 className="type-ui font-semibold">Imported workspaces</h4>
          <Badge variant="blue">
            <EyeIcon aria-hidden />
            Importing only reads
          </Badge>
        </div>
        <ul className="divide-y divide-line">
          {[
            { ws: "ACME-PROD-Alder", match: "Customer: Alder", ok: true },
            { ws: "ACME-PROD-Birch", match: "Customer: Birch", ok: true },
            { ws: "ACME-PROD-Cedar", match: "Customer: Cedar", ok: true },
            { ws: "Reporting (old)", match: "Belongs to no customer", ok: false },
          ].map((row) => (
            <li key={row.ws} className="flex items-center justify-between gap-3 py-3">
              <div className="flex min-w-0 flex-col">
                <span className="truncate type-ui font-medium">{row.ws}</span>
                <span className="type-caption text-ink-muted">{row.match}</span>
              </div>
              <StatusBadge status={row.ok ? "healthy" : "action"} label={row.ok ? "Matched" : "Not matched"} size="sm" />
            </li>
          ))}
        </ul>
      </Frame>
    ),
  },
  {
    id: "deploy",
    title: "Deploy",
    field: "yellow",
    body: "Upload a release of a standard report once, then roll it out in waves. A few customers get it first and the rollout waits for you. If a step fails, it stops before the next wave.",
    visual: (
      <Frame>
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h4 className="type-ui font-semibold">
            standard-reporting <span className="type-data font-normal text-ink-soft">1.2.0</span>
          </h4>
          <Button size="sm">Continue</Button>
        </div>
        <WaveTrack waves={PAUSED} />
        <p className="border-t border-line pt-4 type-caption text-ink-muted">
          5 of 489 customers have 1.2.0. The first wave is done. Check it, then continue with the rest.
        </p>
      </Frame>
    ),
  },
  {
    id: "monitor",
    title: "Monitor",
    field: "teal",
    body: "See the last refresh of every semantic model, the failures and the schedules switched off, and each customer's health with its reasons. What could not be read shows as unknown, never as healthy.",
    visual: (
      <Frame>
        <div className="flex items-center justify-between gap-3">
          <h4 className="type-ui font-semibold">Refresh, Dune Freight</h4>
          <StatusBadge status="unhealthy" size="sm" />
        </div>
        <ul className="divide-y divide-line">
          {[
            { model: "Sales", at: "Today 06:00", status: "failed" as const, label: undefined },
            { model: "Orders", at: "12 Nov 06:00", status: "warning" as const, label: "Schedule off" },
            { model: "Finance", at: "Today 06:02", status: "succeeded" as const, label: undefined },
          ].map((row) => (
            <li key={row.model} className="flex items-center justify-between gap-3 py-3">
              <span className="type-ui font-medium">{row.model}</span>
              <span className="flex items-center gap-2.5">
                <span className="type-data text-ink-muted">{row.at}</span>
                <StatusBadge status={row.status} label={row.label} size="sm" />
              </span>
            </li>
          ))}
        </ul>
        <div className="flex justify-end">
          <Button size="sm" variant="outline">
            Plan a repair
          </Button>
        </div>
      </Frame>
    ),
  },
  {
    id: "repair",
    title: "Repair",
    field: "coral",
    body: "Findings say what needs attention, each with its reason. A repair plan is written from them: failed refreshes started again, schedules switched back on, reports pointed at the right connection. You read every step before it is applied.",
    visual: (
      <Frame>
        <div className="flex items-center justify-between gap-3">
          <h4 className="type-ui font-semibold">Repair plan, Garnet Foods</h4>
          <StatusBadge status="pending" label="Draft" size="sm" />
        </div>
        <ol className="grid grid-cols-[auto_1fr] gap-x-5 gap-y-2.5 type-ui">
          {[
            "Start a refresh of semantic model Sales.",
            "Switch the refresh schedule of semantic model Orders back on.",
          ].map((step, i) => (
            <li key={step} className="col-span-2 grid grid-cols-subgrid">
              <span className="type-data text-ink-muted">{i + 1}</span>
              <span>{step}</span>
            </li>
          ))}
        </ol>
        <div className="flex flex-wrap items-center justify-between gap-3 border-t border-line pt-4">
          <span className="type-caption text-ink-muted">A draft changes nothing until it is applied.</span>
          <Button size="sm" variant="outline">
            Apply
          </Button>
        </div>
      </Frame>
    ),
  },
]

export function Lifecycle() {
  return (
    <section id="lifecycle" aria-labelledby="lifecycle-heading" className="scroll-mt-16">
      <div className="px-5 pb-12 sm:px-8 lg:px-12 lg:pb-16">
        <h2 id="lifecycle-heading" className="type-headline">
          Four jobs. <strong className="font-semibold">One control plane.</strong>
        </h2>
        <p className="mt-4 max-w-[58ch] type-lead text-ink-soft">
          Power BI gives you an API for each operation. PBI-Ops connects them into a lifecycle you can run for one
          customer or five hundred.
        </p>
      </div>
      <StickyStory steps={STORY} className="[&>div:first-child]:top-16 [&>div:first-child]:h-[calc(100svh-4rem)]" />
    </section>
  )
}

/* ------------------------------- Capabilities ------------------------------ */

const CAPABILITIES = [
  ["Onboard", "Create a customer's workspace, access, connections and standard reports from one plan, without opening the Power BI portal."],
  ["Import", "Bring an existing estate in by reading it. A naming rule you confirm maps workspaces to customers."],
  ["Start empty", "Begin on a capacity that holds nothing: write the naming rule, add your standard reports, onboard the first customer."],
  ["Release", "Upload a .rdl or .pbix as a versioned release, see what changed since the last one, and have it checked before it goes out."],
  ["Roll out", "Publish a release in waves: a few customers first, a stop for you to look, and a stop by itself if a wave fails. Take it back the same way."],
  ["Promote", "Send a release to UAT first and promote it to production once it has proved itself there."],
  ["Packs", "Group the reports only some customers buy. Your product says who has which pack, and the plans follow."],
  ["Bind", "Give each customer its own connections, learned from the fleet or written down once, and point its reports at them."],
  ["Monitor", "See health, refresh, connections and access for every customer, each on one screen."],
  ["Find", "List everything that needs attention with its reason: a failed refresh, a missing standard report, access that differs from the usual."],
  ["Repair", "Write a plan from the findings that starts failed refreshes, switches refresh schedules back on and rebinds reports."],
  ["Freshness", "Promise how old a customer's data may be, per customer or per model, and see where the promise was kept."],
  ["Usage", "Count how often each report is opened, and find the standard reports nobody opens. Only counts are kept."],
  ["Subscriptions", "Read the email subscriptions people set up in Power BI, and find those whose owner lost access or that stopped sending."],
  ["Approve", "Have a second person approve plans that remove something, and check the rights a plan needs before it runs."],
  ["Embed", "Let your own product ask for an embed token or an export of a customer's report, with no IDs to keep in step."],
  ["Alert", "Tell a Teams channel or people by email when a refresh, import or plan fails, or a customer drifts."],
  ["Integrate", "Connect other systems with API keys, signed webhooks, a command line, a GitHub Action for pipelines, and an MCP server for your own AI."],
  ["Audit", "Keep every change in the audit log under who made it, and every request sent to Microsoft on the API receipt."],
  ["Offboard", "Retire a customer through a plan that removes access, connections, items and workspaces, with every destructive step marked."],
] as const

export function Capabilities() {
  return (
    <section id="capabilities" aria-labelledby="capabilities-heading" className="scroll-mt-16 px-5 py-24 sm:px-8 lg:px-12 lg:py-36">
      <h2 id="capabilities-heading" className="max-w-[18ch] type-headline">
        Everything a fleet needs, <strong className="font-semibold">from first customer to last.</strong>
      </h2>
      <div className="mt-12 grid grid-cols-1 gap-px border border-line bg-line sm:grid-cols-2 lg:mt-16 xl:grid-cols-5">
        {CAPABILITIES.map(([title, body], i) => (
          <Reveal key={title} delay={(i % 5) * 0.05} className="flex flex-col gap-2 bg-paper p-6 sm:min-h-40">
            <h3 className="type-subtitle">{title}</h3>
            <p className="type-ui text-ink-soft">{body}</p>
          </Reveal>
        ))}
      </div>
    </section>
  )
}

/* -------------------------------- Quick start ------------------------------ */

type Line = { kind: "cmd" | "out" | "note" | "code"; text: string }

const TABS: { id: string; label: string; tag: string; lines: Line[] }[] = [
  {
    id: "run",
    label: "Run it",
    tag: "Two containers",
    lines: [
      { kind: "cmd", text: `git clone ${REPO_URL}.git` },
      { kind: "cmd", text: "cd pbi-ops" },
      { kind: "cmd", text: "docker compose up -d" },
      { kind: "cmd", text: 'docker compose logs server | grep "Setup code"' },
      { kind: "out", text: "This installation has no owner yet. Setup code: ..." },
      { kind: "note", text: '# Open http://localhost:8080 and choose "Explore a demo fleet".' },
    ],
  },
  {
    id: "cli",
    label: "CLI",
    tag: "For pipelines",
    lines: [
      { kind: "cmd", text: "export PBIOPS_URL=https://fleet.example.com" },
      { kind: "cmd", text: "export PBIOPS_API_KEY=pbiops_..." },
      { kind: "cmd", text: "pbi-ops status" },
      { kind: "out", text: "PBI-Ops 1.0.0 at https://fleet.example.com" },
      { kind: "out", text: "Power BI:                 connected" },
      { kind: "out", text: "Embed tokens and exports: available" },
      { kind: "out", text: "Last import:              2026-11-23 06:00 UTC" },
      { kind: "out", text: "Customers:                500" },
      { kind: "cmd", text: "pbi-ops import --wait" },
      { kind: "cmd", text: "pbi-ops findings --fail-if-any" },
      { kind: "out", text: "Nothing needs attention." },
    ],
  },
  {
    id: "action",
    label: "GitHub Action",
    tag: "Publish from CI",
    lines: [
      { kind: "note", text: "# .github/workflows/report.yml" },
      { kind: "code", text: `- uses: ${REPO_URL.replace("https://github.com/", "")}/.github/actions/publish@main` },
      { kind: "code", text: "  with:" },
      { kind: "code", text: "    url: https://fleet.example.com" },
      { kind: "code", text: "    api-key: ${{ secrets.PBIOPS_API_KEY }}" },
      { kind: "code", text: "    file: build/Statement.rdl" },
      { kind: "code", text: "    version: ${{ github.run_number }}" },
      { kind: "code", text: "    environment: UAT" },
      { kind: "code", text: "    apply: true" },
      { kind: "out", text: "Uploaded Statement 412. Rollout written: 489 customers in 4 waves." },
      { kind: "out", text: "Started. The rollout waits after its first wave for a person to look." },
    ],
  },
  {
    id: "kubernetes",
    label: "Kubernetes",
    tag: "Helm chart",
    lines: [
      { kind: "cmd", text: "helm install fleet ./deploy/helm/pbi-ops -f my-values.yaml" },
      { kind: "out", text: "STATUS: deployed" },
      { kind: "cmd", text: "curl https://fleet.example.com/health/ready" },
      { kind: "out", text: '{"status":"ok","checks":{"database":{"status":"ok",' },
      { kind: "out", text: '  "detail":"The database answers and is up to date."}}}' },
      { kind: "cmd", text: "curl -s -H \"Authorization: Bearer $METRICS_TOKEN\" \\" },
      { kind: "code", text: "  https://fleet.example.com/metrics | grep customers_by_health" },
      { kind: "out", text: 'pbiops_customers_by_health{health="healthy"} 72' },
      { kind: "out", text: 'pbiops_customers_by_health{health="warning"} 413' },
      { kind: "out", text: 'pbiops_customers_by_health{health="unhealthy"} 15' },
      { kind: "out", text: 'pbiops_customers_by_health{health="unknown"} 0' },
    ],
  },
  {
    id: "host-api",
    label: "Host API",
    tag: "/api/v1",
    lines: [
      { kind: "cmd", text: "curl -X POST \\" },
      { kind: "code", text: "  $PBIOPS_URL/api/v1/customers/contoso/reports/$REPORT_ID/embed-token \\" },
      { kind: "code", text: '  -H "Authorization: Bearer $PBIOPS_API_KEY" \\' },
      { kind: "code", text: '  -H "Content-Type: application/json" \\' },
      { kind: "code", text: "  -d '{}'" },
      { kind: "out", text: "{" },
      { kind: "out", text: '  "token": "...",' },
      { kind: "out", text: '  "tokenId": "...",' },
      { kind: "out", text: '  "expiresAt": "2026-11-23T07:00:00Z",' },
      { kind: "out", text: '  "reportId": "...",' },
      { kind: "out", text: '  "embedUrl": "..."' },
      { kind: "out", text: "}" },
    ],
  },
  {
    id: "mcp",
    label: "Your AI",
    tag: "/api/v1/mcp",
    lines: [
      { kind: "note", text: "# In your AI client's MCP settings, with an API key:" },
      { kind: "code", text: '{ "mcpServers": { "pbi-ops": {' },
      { kind: "code", text: '    "type": "http",' },
      { kind: "code", text: '    "url": "https://fleet.example.com/api/v1/mcp",' },
      { kind: "code", text: '    "headers": { "Authorization": "Bearer pbiops_..." }' },
      { kind: "code", text: "} } }" },
      { kind: "note", text: "# Ask it to onboard a customer. It writes the plan; applying asks you:" },
      { kind: "out", text: 'Apply "Onboard Newco"? It has 9 steps for 1 customer.' },
      { kind: "out", text: 'This changes Power BI. Type "ACME-PROD-Newco" to go on.' },
    ],
  },
]

function Terminal() {
  const [tab, setTab] = React.useState(0)
  // Every line is on screen from the start, dimmed. Typing inks them in; it never hides them.
  const [shown, setShown] = React.useState(0)
  const [copied, setCopied] = React.useState(false)
  const ref = React.useRef<HTMLDivElement>(null)
  const inView = useInView(ref, { once: true, margin: "0px 0px -20% 0px" })
  const current = TABS[tab]!

  // Lines arrive one at a time once the window is on screen, and again on each tab change.
  React.useEffect(() => {
    if (motionIsOff()) {
      setShown(current.lines.length)
      return
    }
    if (!inView) return
    setShown(0)
    let n = 0
    const timer = window.setInterval(() => {
      n++
      setShown(n)
      if (n >= current.lines.length) window.clearInterval(timer)
    }, 150)
    return () => window.clearInterval(timer)
  }, [inView, current])

  React.useEffect(() => {
    if (!copied) return
    const t = window.setTimeout(() => setCopied(false), 1400)
    return () => window.clearTimeout(t)
  }, [copied])

  const copyText = current.lines
    .filter((l) => l.kind === "cmd" || l.kind === "code")
    .map((l) => l.text)
    .join("\n")

  return (
    <div ref={ref} className="overflow-hidden rounded-md bg-rail text-rail-fg shadow-float">
      <div className="flex items-center justify-between gap-3 border-b border-rail-line pr-2">
        <div role="tablist" aria-label="Examples" className="flex">
          {TABS.map((t, i) => (
            <button
              key={t.id}
              type="button"
              role="tab"
              id={`tab-${t.id}`}
              aria-selected={i === tab}
              aria-controls="terminal-panel"
              onClick={() => setTab(i)}
              className={cn(
                "h-11 border-r border-rail-line px-4 font-mono type-caption transition-colors duration-(--dur-fast) focus-visible:-outline-offset-2 focus-visible:outline-brand",
                i === tab ? "bg-rail-active text-rail-fg" : "text-rail-muted hover:bg-rail-hover hover:text-rail-fg"
              )}
            >
              {t.label}
            </button>
          ))}
        </div>
        <span className="ml-auto bg-brand px-2 py-1 font-mono type-label text-brand-ink max-sm:hidden">{current.tag}</span>
        <button
          type="button"
          onClick={() => {
            void navigator.clipboard?.writeText(copyText)
            setCopied(true)
          }}
          className="inline-flex h-8 items-center gap-1.5 px-2.5 font-mono type-label text-rail-muted transition-colors hover:text-rail-fg focus-visible:outline-brand"
        >
          {copied ? <CheckIcon aria-hidden className="size-3.5 text-brand" /> : <CopyIcon aria-hidden className="size-3.5" />}
          {copied ? "Copied" : "Copy"}
        </button>
      </div>

      <div id="terminal-panel" role="tabpanel" aria-labelledby={`tab-${current.id}`} className="overflow-x-auto p-5 sm:p-6">
        <pre className="min-h-[19.5rem] font-mono type-caption leading-6">
          {current.lines.map((line, i) => (
            <span
              key={`${current.id}-${i}`}
              className={cn(
                "block whitespace-pre transition-opacity duration-(--dur-base)",
                i < shown ? "opacity-100" : "opacity-35",
                line.kind === "out" && "text-rail-muted",
                line.kind === "note" && "pt-3 text-brand"
              )}
            >
              {line.kind === "cmd" ? <span className="text-brand select-none">$ </span> : null}
              {line.text}
            </span>
          ))}
        </pre>
      </div>

      <p className="border-t border-rail-line px-5 py-3 font-mono type-label font-normal text-rail-muted sm:px-6">
        <span className="sm:hidden">{current.tag}. </span>Output shown is illustrative.
      </p>
    </div>
  )
}

export function QuickStart() {
  return (
    <section id="quickstart" aria-labelledby="quickstart-heading" className="scroll-mt-16 bg-mist-soft px-5 py-24 sm:px-8 lg:px-12 lg:py-36">
      <div className="grid grid-cols-1 items-start gap-12 lg:grid-cols-[minmax(0,5fr)_minmax(0,7fr)] lg:gap-16">
        <div>
          <h2 id="quickstart-heading" className="max-w-[14ch] type-headline">
            Try a fleet <strong className="font-semibold">before you have one.</strong>
          </h2>
          <p className="mt-4 max-w-[46ch] type-lead text-ink-soft">
            PBI-Ops is two containers: the server and PostgreSQL. Choose the demo fleet in setup and you get an
            invented estate of 500 customers, shaped like a real one. Everything works in it, and nothing you do there
            reaches Power BI.
          </p>
          <ul className="mt-8 flex max-w-[46ch] flex-col divide-y divide-line-strong border-y border-line-strong">
            {[
              ["Plans you read first", "Every change is a list of steps written from the last import. Nothing happens until someone applies it."],
              ["One server, four ways in", "The admin UI, the host API, the command line and the MCP server for your own AI all go through the server. Only the server talks to Power BI."],
              ["No data source credential kept", "A plan that creates a connection asks for the credential when it is applied, uses it once and does not store it."],
            ].map(([title, body]) => (
              <li key={title} className="flex flex-col gap-1 py-4">
                <span className="type-ui font-semibold">{title}</span>
                <span className="type-ui text-ink-soft">{body}</span>
              </li>
            ))}
          </ul>
        </div>
        <Reveal y={28}>
          <Terminal />
        </Reveal>
      </div>
    </section>
  )
}
