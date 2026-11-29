import {
  Badge,
  Button,
  cn,
  Marquee,
  motionIsOff,
  Reveal,
  StatusBadge,
  StickyStory,
  type StoryStep,
  type Wave,
  WaveTrack,
} from "@pbi-ops/ui"
import { ArrowRightIcon, CheckIcon, EyeIcon } from "lucide-react"
import * as React from "react"
import { Block, Section } from "./section"

/* ------------------------------ Hero vignette ------------------------------ */

const STEPS = ["Import package", "Bind customer parameters", "Refresh semantic model", "Verify reports"]
const TARGETS = 14

/**
 * The hero's looping scene: one release working through its steps, then landing
 * on customer cells. With reduced motion it rests on the finished frame.
 */
function ReleaseVignette() {
  const reduce = React.useMemo(motionIsOff, [])
  const [tick, setTick] = React.useState(reduce ? STEPS.length + TARGETS : 0)
  const total = STEPS.length + TARGETS + 6

  React.useEffect(() => {
    if (reduce) return
    const t = window.setInterval(() => setTick((n) => (n + 1) % total), tick < STEPS.length ? 900 : 170)
    return () => window.clearInterval(t)
  }, [reduce, total, tick < STEPS.length])

  const landed = Math.max(0, Math.min(TARGETS, tick - STEPS.length))

  return (
    <div className="flex w-full max-w-sm flex-col gap-5" aria-hidden>
      <div className="overflow-hidden rounded-md bg-surface shadow-raise">
        <div className="flex items-center justify-between gap-3 bg-rail px-4 py-2.5 text-rail-fg">
          <span className="flex items-center gap-2 type-ui font-medium">
            <span className="size-2 bg-brand" />
            standard-reporting
          </span>
          <span className="type-data text-rail-muted">1.2.0</span>
        </div>
        <ul className="flex flex-col p-2">
          {STEPS.map((step, i) => {
            const state = tick > i ? "done" : tick === i ? "running" : "pending"
            return (
              <li
                key={step}
                className={cn(
                  "flex items-center justify-between gap-3 px-2 py-2 type-ui transition-colors duration-(--dur-base)",
                  state === "running" && "bg-running-bg text-running-fg",
                  state === "pending" && "text-ink-muted"
                )}
              >
                {step}
                {state === "done" ? (
                  <CheckIcon className="size-4 animate-pop text-healthy-fg" />
                ) : state === "running" ? (
                  <span className="mr-1 size-2 animate-pulse-ring rounded-full bg-running-solid text-running-solid" />
                ) : (
                  <span className="mr-1 size-2 rounded-full border border-neutral-solid" />
                )}
              </li>
            )
          })}
        </ul>
      </div>

      <div className="flex items-center gap-[5px]">
        {Array.from({ length: TARGETS }, (_, i) => (
          <span
            key={i}
            className={cn(
              "aspect-square flex-1 transition-[background-color,transform] duration-(--dur-base) ease-out",
              i < landed ? "bg-healthy-solid" : i === landed && tick >= STEPS.length ? "scale-125 bg-brand" : "bg-mist-deep"
            )}
          />
        ))}
      </div>
    </div>
  )
}

/* ------------------------------- Pinned story ------------------------------ */

function Frame({ children, className }: { children: React.ReactNode; className?: string }) {
  return <div className={cn("flex w-full max-w-md flex-col gap-4 rounded-xl bg-surface p-5 shadow-raise", className)}>{children}</div>
}

const GATED: Wave[] = [
  { label: "Canary", size: 1, done: 1, state: "done" },
  { label: "Early", size: 5, done: 5, state: "done" },
  { label: "Wide", size: 25, done: 25, state: "done" },
  { label: "Remaining", size: 469, done: 0, state: "gate" },
]

const STORY: StoryStep[] = [
  {
    id: "observe",
    title: "Observe",
    field: "blue",
    body: "Connect a Microsoft organization and discover what is already there. Adoption is read-only until you say otherwise.",
    visual: (
      <Frame>
        <div className="flex items-center justify-between gap-3">
          <h4 className="type-ui font-semibold">Discovered workspaces</h4>
          <Badge variant="blue">
            <EyeIcon aria-hidden />
            Read-only
          </Badge>
        </div>
        <ul className="divide-y divide-line">
          {[
            { ws: "Alder Logistics BI", match: "Matched to Alder Logistics", ok: true },
            { ws: "Birch Dental Reports", match: "Matched to Birch Dental", ok: true },
            { ws: "Reporting (old)", match: "2 possible customers", ok: false },
          ].map((row) => (
            <li key={row.ws} className="flex items-center justify-between gap-3 py-2.5">
              <div className="flex min-w-0 flex-col">
                <span className="truncate type-ui font-medium">{row.ws}</span>
                <span className="type-caption text-ink-muted">{row.match}</span>
              </div>
              <StatusBadge status={row.ok ? "healthy" : "action"} label={row.ok ? "Ready to adopt" : "Needs a match"} size="sm" />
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
    body: "Publish a report package once, then roll it out in waves. A canary goes first; the final wave waits for approval.",
    visual: (
      <Frame>
        <div className="flex items-center justify-between gap-3">
          <h4 className="type-ui font-semibold">standard-reporting 1.2.0</h4>
          <Button size="sm">Approve final wave</Button>
        </div>
        <WaveTrack waves={GATED} />
      </Frame>
    ),
  },
  {
    id: "monitor",
    title: "Monitor",
    field: "teal",
    body: "See every customer's refresh and health in one place, with the source error and the last good run beside it.",
    visual: (
      <Frame>
        <h4 className="type-ui font-semibold">Refresh history, Dune Freight</h4>
        <ul className="divide-y divide-line">
          {[
            { at: "Today 06:00", status: "failed" as const, note: "Credentials rejected" },
            { at: "Yesterday 06:00", status: "succeeded" as const, note: "3 min 12 s" },
            { at: "18 Nov 06:00", status: "succeeded" as const, note: "3 min 04 s" },
          ].map((row) => (
            <li key={row.at} className="flex items-center justify-between gap-3 py-2.5">
              <span className="type-data text-ink-soft">{row.at}</span>
              <span className="flex items-center gap-2.5">
                <span className="type-caption text-ink-muted">{row.note}</span>
                <StatusBadge status={row.status} size="sm" />
              </span>
            </li>
          ))}
        </ul>
      </Frame>
    ),
  },
  {
    id: "repair",
    title: "Repair",
    field: "coral",
    body: "Compare desired state with what Power BI reports. Preview the repair, with its risk, before anything changes.",
    visual: (
      <Frame>
        <div className="flex items-center justify-between gap-3">
          <h4 className="type-ui font-semibold">Drift, Garnet Foods</h4>
          <StatusBadge status="warning" label="1 finding" size="sm" />
        </div>
        <dl className="grid grid-cols-[auto_1fr] gap-x-4 gap-y-2 type-ui">
          <dt className="text-ink-muted">Parameter</dt>
          <dd className="type-data">DatabaseName</dd>
          <dt className="text-ink-muted">Desired</dt>
          <dd className="type-data text-healthy-fg">garnet_prod</dd>
          <dt className="text-ink-muted">Observed</dt>
          <dd className="type-data text-critical-fg">garnet_test</dd>
        </dl>
        <div className="flex items-center justify-between gap-3 border-t border-line pt-4">
          <span className="type-caption text-ink-muted">Safe to repair, no data is deleted</span>
          <Button size="sm" variant="outline">
            Preview repair
          </Button>
        </div>
      </Frame>
    ),
  },
]

/* -------------------------------- Ruled grid ------------------------------- */

const CAPABILITIES = [
  ["Onboard", "Create a customer, a workspace and its first reports without touching the Power BI portal."],
  ["Adopt", "Bring an existing workspace under management without deleting or recreating anything."],
  ["Package", "Define a standard report package once and version every release of it."],
  ["Bind", "Keep each customer's database settings and permissions apart from the shared template."],
  ["Roll out", "Ship a change in controlled waves, with retries, approvals and stop rules."],
  ["Monitor", "See the real state of every customer's workspace, reports and refreshes."],
  ["Detect drift", "Find the differences between desired and observed state, and preview a safe repair."],
  ["Audit", "Keep a record of every operation: who asked, what ran, what Power BI answered."],
  ["Recover", "Jobs survive a restart and resume from the last safe step without repeating side effects."],
  ["Offboard", "Retire a customer through a reviewable process that follows your retention policy."],
] as const

const BAND = [
  "PBIX",
  "PBIP / TMDL",
  "Service principals",
  "Service principal profiles",
  "Microsoft Entra ID",
  "PostgreSQL",
  "Docker Compose",
  "OpenTelemetry",
  "GitHub Actions",
  "OpenAPI",
  "Apache-2.0 (proposed)",
]

export function LandingSection() {
  return (
    <Section
      id="landing"
      title={
        <>
          The front door speaks <strong className="font-semibold">the same language.</strong>
        </>
      }
      lead="The landing page uses the app's tokens with the volume turned up: display type, whole-region colour fields and scroll-driven motion. The copy in these specimens is sample copy; the patterns are what carries over."
    >
      <Block
        title="Hero"
        note="Headline on paper, a looping product scene beside it on Deploy's yellow field with the dot grid. The scene shows the product doing its job; it is never a stock illustration."
      >
        <div className="grid overflow-hidden rounded-md border border-line bg-paper lg:grid-cols-[5fr_6fr]">
          <div className="flex flex-col justify-between gap-10 p-8 lg:p-12">
            <Reveal>
              <h4 className="max-w-[12ch] type-display">Run Power BI for every customer.</h4>
            </Reveal>
            <Reveal delay={0.12} className="flex flex-col items-start gap-6">
              <p className="max-w-[38ch] type-lead text-ink-soft">
                Provision, deploy, monitor and maintain reports and workspaces across hundreds of customers from one
                place.
              </p>
              <div className="flex flex-wrap gap-3">
                <Button size="lg">
                  Get started
                  <ArrowRightIcon aria-hidden />
                </Button>
                <Button size="lg" variant="outline">
                  Read the docs
                </Button>
              </div>
            </Reveal>
          </div>
          <div className="dot-grid grid min-h-96 place-items-center bg-field-yellow p-8 lg:p-12">
            <ReleaseVignette />
          </div>
        </div>
      </Block>

      <Block
        title="Pinned story"
        note="A side panel holds still while product fragments scroll past. Its field colour, number and copy change with the step in view. Numbers appear because the lifecycle is a real order. Scroll through it; below 1024px it becomes a plain stack."
      >
        <div className="overflow-clip rounded-md border border-line">
          <StickyStory steps={STORY} />
        </div>
      </Block>

      <Block
        title="Ruled grid"
        note="Peers go in a hairline matrix, not a row of cards. No icons: the word is the label."
      >
        <div className="grid grid-cols-1 gap-px overflow-hidden rounded-md border border-line bg-line sm:grid-cols-2 xl:grid-cols-5">
          {CAPABILITIES.map(([title, body], i) => (
            <Reveal key={title} delay={(i % 5) * 0.05} className="flex min-h-36 flex-col gap-2 bg-paper p-5">
              <h4 className="type-ui font-semibold">{title}</h4>
              <p className="type-ui text-ink-soft">{body}</p>
            </Reveal>
          ))}
        </div>
      </Block>

      <Block
        title="Band"
        note="A slow marquee for things that are a list and not a claim: formats, identities, the stack. It pauses under the pointer and under keyboard focus."
      >
        <Marquee duration={44} gap="0.75rem" className="rounded-md bg-rail py-5">
          {BAND.map((item) => (
            <span key={item} className="flex h-9 shrink-0 items-center border border-rail-line px-4 type-data text-rail-fg">
              {item}
            </span>
          ))}
        </Marquee>
      </Block>

      <Block
        title="Closing call"
        note="The one place yellow owns a whole region: the last field before the ink footer, with an ink button on it."
      >
        <div className="flex flex-col items-start gap-8 rounded-md bg-brand p-8 text-brand-ink lg:flex-row lg:items-end lg:justify-between lg:p-14">
          <Reveal>
            <h4 className="max-w-[16ch] type-headline">
              Five hundred workspaces. <strong className="font-semibold">One place to run them.</strong>
            </h4>
          </Reveal>
          <div className="flex flex-col items-start gap-3">
            <Button size="lg" className="bg-brand-ink text-brand hover:bg-brand-ink/85">
              Star on GitHub
              <ArrowRightIcon aria-hidden />
            </Button>
          </div>
        </div>
      </Block>
    </Section>
  )
}
