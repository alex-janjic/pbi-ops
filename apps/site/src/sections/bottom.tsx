import { Button, cn, FormationMark, Reveal, StatusBadge, useStill, Wordmark } from "@pbi-ops/ui"
import { ArrowRightIcon, CheckIcon, StarIcon } from "lucide-react"
import { useInView } from "motion/react"
import * as React from "react"
import { DOCS_URL, REPO_URL } from "../config"
import { GitHubMark } from "./top"

/* ------------------------------- Architecture ------------------------------ */

const LAYERS: { label: string; note: string; nodes: string[]; outside?: boolean }[] = [
  { label: "You", note: "Four ways in, one server.", nodes: ["Admin UI", "Command line", "Your product", "Your AI"] },
  { label: "Control plane", note: "Sign-in, roles, API keys.", nodes: ["Admin API", "Host API", "MCP server", "PostgreSQL"] },
  { label: "Engine", note: "Plans run one at a time.", nodes: ["Imports", "Plans", "Webhooks and alerts"] },
  { label: "Guards", note: "Exact routes, your scope.", nodes: ["Read pipeline", "Write assembly", "API receipt"] },
  { label: "Microsoft", note: "Your tenant, your capacities.", nodes: ["Power BI REST", "Fabric REST", "Entra ID"], outside: true },
]

const STACK = [
  ["Runtime", ".NET 10 LTS, ASP.NET Core"],
  ["Admin UI", "React and TypeScript"],
  ["State", "PostgreSQL: the imported estate, plans, releases, the audit log"],
  ["Jobs", "Background work inside the server. No Kafka, no service bus."],
  ["Logs", "Standard output. No passwords, keys, tokens or request bodies."],
  ["Packaging", "One container image for amd64 and arm64, a Helm chart, and the command line as a .NET tool."],
  ["Watching", "Health endpoints for probes, and Prometheus metrics for the fleet and the server."],
  ["Tenants", "Several Power BI tenants in one installation, each kept apart down to its queries."],
  ["Sign-in", "Owner, operator and viewer roles, single sign-on, and a second person for removals."],
]

function Diagram() {
  const ref = React.useRef<HTMLOListElement>(null)
  const inView = useInView(ref, { once: true, margin: "0px 0px -25% 0px" })
  const still = useStill()
  const on = inView || still

  return (
    <ol ref={ref} className="flex flex-col">
      {LAYERS.map((layer, i) => (
        <li key={layer.label} className="flex flex-col">
          {i > 0 ? (
            <span
              aria-hidden
              className="ml-6 h-7 w-px origin-top bg-ink transition-transform duration-(--dur-slow) ease-out sm:ml-[10.5rem]"
              style={{ transform: on ? "scaleY(1)" : "scaleY(0)", transitionDelay: still ? "0ms" : `${i * 160}ms` }}
            />
          ) : null}
          <div
            className={cn(
              "grid gap-x-6 gap-y-3 border p-4 transition-[opacity,transform] duration-(--dur-scene) ease-out sm:grid-cols-[8rem_1fr] sm:items-center",
              layer.outside ? "border-dashed border-line-strong bg-mist-soft" : "border-line-strong bg-surface"
            )}
            style={{
              opacity: on ? 1 : 0.3,
              transform: on ? "none" : "translateY(10px)",
              transitionDelay: still ? "0ms" : `${i * 160 + 60}ms`,
            }}
          >
            <div className="flex flex-col">
              <span className="font-mono type-caption font-medium">{layer.label}</span>
              <span className="type-label font-normal text-ink-muted">{layer.note}</span>
            </div>
            <ul className="flex flex-wrap gap-2">
              {layer.nodes.map((node) => (
                <li
                  key={node}
                  className={cn(
                    "px-3 py-2 type-ui font-medium",
                    layer.outside ? "border border-line-strong text-ink-soft" : "bg-ink text-ink-inverse"
                  )}
                >
                  {node}
                </li>
              ))}
            </ul>
          </div>
        </li>
      ))}
    </ol>
  )
}

export function Architecture() {
  return (
    <section id="architecture" aria-labelledby="architecture-heading" className="scroll-mt-16 px-5 py-24 sm:px-8 lg:px-12 lg:py-36">
      <div className="grid grid-cols-1 items-start gap-12 lg:grid-cols-[minmax(0,5fr)_minmax(0,7fr)] lg:items-center lg:gap-16">
        <div>
          <h2 id="architecture-heading" className="max-w-[14ch] type-headline">
            Boring technology, <strong className="font-semibold">on purpose.</strong>
          </h2>
          <p className="mt-4 max-w-[46ch] type-lead text-ink-soft">
            A control plane you run yourself should be easy to reason about at three in the morning. One server, one
            database.
          </p>
          <dl className="mt-8 flex flex-col divide-y divide-line border-y border-line">
            {STACK.map(([term, value]) => (
              <div key={term} className="grid grid-cols-[6.5rem_1fr] gap-4 py-3">
                <dt className="font-mono type-caption text-ink-muted">{term}</dt>
                <dd className="type-ui">{value}</dd>
              </div>
            ))}
          </dl>
        </div>
        <Diagram />
      </div>
    </section>
  )
}

/* --------------------------------- Promises -------------------------------- */

const PROMISES = [
  ["Read first, write second", "Importing only reads. A change is a plan written from the last import, and writing one sends nothing to Power BI."],
  ["No surprise changes", "Nothing changes in the background. A person applies a plan they have read, and in a real tenant types what it changes first."],
  ["The owner decides how far", "Each connection is set to read and change, change only what PBI-Ops creates, or read only. Whoever runs the server can hold every connection back."],
  ["Nothing leaves its scope", "Every request to Microsoft passes a guard with a list of exact routes and the capacities you chose. An API key cannot reach one customer's report by naming another."],
  ["Recoverable jobs", "Every step of a plan is safe to repeat. A plan that stops is continued from where it was, and a running plan survives a restart of the server."],
  ["Honest feature support", "The connection check and the rights check say what the identity can do before it is asked to. \"Cannot tell\" is never a polite word for missing."],
  ["Useful without AI", "Core operations are deterministic and testable. PBI-Ops has no AI of its own and sends nothing to one."],
  ["Your AI asks first", "Connect your own AI through the MCP server and it can read the fleet and write a plan. Applying one asks you, and it cannot answer for you."],
]

export function Principles() {
  return (
    <section aria-labelledby="principles-heading" className="bg-field-teal px-5 py-24 text-field-ink sm:px-8 lg:px-12 lg:py-36">
      <h2 id="principles-heading" className="max-w-[20ch] type-headline">
        What it promises, <strong className="font-semibold">and how it keeps each one.</strong>
      </h2>
      {/* Peers in a ruled matrix: one column on a phone, two from 640px, four across from 1024px. */}
      <ul className="mt-12 grid grid-cols-1 gap-px border border-field-ink/20 bg-field-ink/20 sm:grid-cols-2 lg:mt-16 lg:grid-cols-4">
        {PROMISES.map(([title, body], i) => (
          <li key={title} className="bg-field-teal">
            <Reveal delay={(i % 4) * 0.05} className="flex h-full flex-col gap-3 p-6">
              <CheckIcon aria-hidden className="size-5" />
              <h3 className="type-subtitle">{title}</h3>
              <p className="type-body text-field-ink-soft">{body}</p>
            </Reveal>
          </li>
        ))}
      </ul>
    </section>
  )
}

/* --------------------------------- Roadmap --------------------------------- */

const GATES = [
  { id: "G0", name: "Foundation", must: "Clean repository, technical spike, identity decision, simulator and test harness.", state: "done" },
  { id: "G1", name: "Observe", must: "Connect to a tenant, discover and safely adopt existing customers and workspaces, show inventory.", state: "done" },
  { id: "G2", name: "Operate one", must: "Provision one customer, deploy its standard reports, bind them to its connections and monitor refresh end to end.", state: "done" },
  { id: "G3", name: "Operate many", must: "Release a report to many customers with job recovery, wave control and an audit trail.", state: "done" },
  { id: "G4", name: "Fleet beta", must: "Stable operations on a 500-customer simulated fleet, plus a real pilot.", state: "done" },
  { id: "G5", name: "OSS 1.0", must: "Documentation, the Apache-2.0 licence, a container image and Helm chart, a security policy and a public issue tracker.", state: "done" },
] as const

const GATE_STATE = {
  done: { status: "succeeded", label: "Done" },
  progress: { status: "running", label: "In progress" },
} as const

/** How far the track is filled: up to the middle of the gate in progress, or all the way once every gate is met. */
const CURRENT = GATES.findIndex((gate) => (gate.state as string) === "progress")
const PROGRESS = CURRENT < 0 ? "100%" : `${((CURRENT + 0.5) / GATES.length) * 100}%`

export function Roadmap() {
  const ref = React.useRef<HTMLDivElement>(null)
  const inView = useInView(ref, { once: true, margin: "0px 0px -20% 0px" })
  const still = useStill()
  const on = inView || still

  return (
    <section id="roadmap" aria-labelledby="roadmap-heading" className="scroll-mt-16 px-5 py-24 sm:px-8 lg:px-12 lg:py-36">
      <h2 id="roadmap-heading" className="max-w-[16ch] type-headline">
        Shipped by gates, <strong className="font-semibold">not by dates.</strong>
      </h2>
      <p className="mt-4 max-w-[58ch] type-lead text-ink-soft">
        Each gate lists what must be true before the next one opens. All six are met: PBI-Ops 1.0 is released, and
        what comes next is shaped by the issues people open.
      </p>

      <div ref={ref} className="mt-12 lg:mt-16">
        <div aria-hidden className="relative hidden h-3 bg-mist xl:block">
          <div
            className={cn(
              "absolute inset-y-0 left-0 transition-[width] duration-[1400ms] ease-out",
              CURRENT < 0
                ? "bg-healthy-solid"
                : "animate-march bg-[repeating-linear-gradient(90deg,var(--running-solid)_0_4px,var(--running-fg)_4px_8px)]"
            )}
            style={{ width: on ? PROGRESS : "0%" }}
          />
          {CURRENT < 0 ? null : (
            <div
              className="absolute inset-y-0 w-3 -translate-x-1/2 bg-brand transition-[left] duration-[1400ms] ease-out"
              style={{ left: on ? PROGRESS : "0%" }}
            />
          )}
        </div>
        <ol className="grid gap-px border border-line bg-line sm:grid-cols-2 lg:grid-cols-3 xl:mt-6 xl:grid-cols-6">
          {GATES.map((gate) => (
            <li key={gate.id} className="flex flex-col gap-3 bg-paper p-5">
              <div className="flex items-center justify-between gap-2">
                <span className="font-mono type-subtitle font-medium">{gate.id}</span>
                <StatusBadge {...GATE_STATE[gate.state]} size="sm" />
              </div>
              <h3 className="type-subtitle">{gate.name}</h3>
              <p className="type-ui text-ink-soft">{gate.must}</p>
            </li>
          ))}
        </ol>
      </div>
    </section>
  )
}

/* ----------------------------- Closing and footer -------------------------- */

export function Closing() {
  return (
    <section aria-labelledby="closing-heading" className="bg-brand px-5 py-24 text-brand-ink sm:px-8 lg:px-12 lg:py-40">
      <div className="flex flex-col gap-12 lg:flex-row lg:items-end lg:justify-between">
        <Reveal y={24}>
          <h2 id="closing-heading" className="max-w-[12ch] type-display">
            Built in the open. <strong className="font-semibold">Come build it.</strong>
          </h2>
        </Reveal>
        <Reveal delay={0.12} className="flex max-w-[44ch] flex-col items-start gap-6">
          <p className="type-lead">
            PBI-Ops 1.0 is open source under Apache-2.0 and ready to use. A star helps other Power BI teams find it;
            an issue describing how you run your fleet helps even more.
          </p>
          <div className="flex flex-wrap gap-3">
            <Button asChild size="lg" className="bg-brand-ink text-brand hover:bg-brand-ink/85">
              <a href={REPO_URL}>
                <StarIcon aria-hidden />
                Star on GitHub
              </a>
            </Button>
            <Button asChild size="lg" variant="outline" className="border-brand-ink text-brand-ink hover:bg-brand-ink hover:text-brand">
              <a href={DOCS_URL}>
                Read the docs
                <ArrowRightIcon aria-hidden />
              </a>
            </Button>
          </div>
        </Reveal>
      </div>
    </section>
  )
}

const FOOTER = [
  {
    title: "Product",
    links: [
      ["Tour", "/#tour"],
      ["Lifecycle", "/#lifecycle"],
      ["Capabilities", "/#capabilities"],
      ["Quick start", "/#quickstart"],
      ["Architecture", "/#architecture"],
      ["Roadmap", "/#roadmap"],
    ],
  },
  {
    title: "Documentation",
    links: [
      ["Overview", DOCS_URL],
      ["Getting started", `${DOCS_URL}/getting-started`],
      ["Security model", `${DOCS_URL}/security`],
      ["Host API", `${DOCS_URL}/host-api`],
      ["MCP server", `${DOCS_URL}/mcp`],
      ["Kubernetes", `${DOCS_URL}/kubernetes`],
    ],
  },
  {
    title: "Project",
    links: [
      ["Source code", REPO_URL],
      ["Issues", `${REPO_URL}/issues`],
      ["Releases", `${REPO_URL}/releases`],
      ["Licence", `${REPO_URL}/blob/main/LICENSE`],
    ],
  },
] as const

export function Footer() {
  return (
    <footer className="bg-rail px-5 py-16 text-rail-fg sm:px-8 lg:px-12 lg:py-20">
      <div className="grid gap-12 sm:grid-cols-3 lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)_minmax(0,1fr)_minmax(0,1fr)]">
        <div className="flex flex-col items-start gap-5 sm:col-span-3 lg:col-span-1">
          <FormationMark className="size-14" />
          <p className="max-w-[26ch] type-title font-normal">The open-source control plane for Power BI at scale.</p>
          <a
            href={REPO_URL}
            className="inline-flex items-center gap-2 font-mono type-caption text-rail-muted hover:text-rail-fg focus-visible:outline-brand"
          >
            <GitHubMark />
            alex-janjic/pbi-ops
          </a>
        </div>
        {FOOTER.map((col) => (
          <nav key={col.title} aria-label={col.title}>
            <h2 className="font-mono type-caption text-rail-muted">{col.title}</h2>
            <ul className="mt-4 flex flex-col gap-2.5">
              {col.links.map(([label, href]) => (
                <li key={label}>
                  <a href={href} className="type-ui hover:underline focus-visible:outline-brand">
                    {label}
                  </a>
                </li>
              ))}
            </ul>
          </nav>
        ))}
      </div>
      <div className="mt-16 flex flex-col gap-4 border-t border-rail-line pt-6 lg:flex-row lg:items-start lg:justify-between">
        <Wordmark className="type-ui" />
        <p className="max-w-[78ch] type-label font-normal text-rail-muted">
          PBI-Ops is an independent open-source project and is not affiliated with, endorsed by or sponsored by
          Microsoft. Power BI, Microsoft Fabric, Azure and Microsoft Entra are trademarks of the Microsoft group of
          companies. Licensed under Apache-2.0. Fleet data shown on this site is simulated.
        </p>
      </div>
    </footer>
  )
}
