import { cn, motionIsOff, Reveal } from "@pbi-ops/ui"
import { useInView } from "motion/react"
import * as React from "react"
import { DOCS_URL } from "../config"
import type { Theme } from "./top"

/*
 * The product itself, not a drawing of it: the screenshots in docs/images, taken from the demo fleet by
 * apps/web/screenshots. The README shows the same pictures, so they are made once and kept in step.
 */
const IMAGES = import.meta.glob<string>("../../../../docs/images/*.png", { eager: true, query: "?url", import: "default" })

function image(name: string, theme: Theme) {
  return IMAGES[`../../../../docs/images/${name}-${theme}.png`] ?? ""
}

const SCREENS = [
  {
    id: "fleet",
    label: "Fleet",
    path: "/",
    line: "Every customer as one cell, coloured by health, with the ones that need you first.",
    alt: "The fleet overview: 500 customers as cells coloured by health, and a table of those that need attention first.",
  },
  {
    id: "setup-import",
    label: "Import",
    path: "/setup/import",
    line: "The estate read in one pass: workspaces, reports, models, access, connections, refresh and usage.",
    alt: "The import: 560 workspaces, 50,641 reports and 12,729 semantic models read, each step reporting what it did.",
  },
  {
    id: "customer",
    label: "Customer",
    path: "/customers/birchenergy",
    line: "One page per customer: its workspaces, its models and what they read from, its refresh and findings.",
    alt: "A customer's page: its health, its workspace, and its semantic models with their last refresh and database.",
  },
  {
    id: "findings",
    label: "Findings",
    path: "/findings",
    line: "Everything that needs attention, each with its reason, and a repair plan written from the list.",
    alt: "Findings: 18 critical and 531 warnings, each with a reason, a link into Power BI and a way to dismiss it.",
  },
  {
    id: "catalog",
    label: "Catalog",
    path: "/catalog",
    line: "The standard set worked out from what customers have, and how far its versions have drifted.",
    alt: "The catalog: the standard items across 495 customers, with coverage, what is missing and version drift.",
  },
  {
    id: "rollout",
    label: "Rollout",
    path: "/changes/plan",
    line: "A release to 500 customers in six waves, read in full before anyone applies it.",
    alt: "A draft rollout to 500 customers in six waves: what to know before applying, and every step, none done yet.",
  },
  {
    id: "refresh",
    label: "Freshness",
    path: "/refresh",
    line: "How old each customer's data is against your promise, and the model that holds it back.",
    alt: "Freshness: 419 customers within the 24-hour promise and 65 older than promised, each with the model behind it.",
  },
  {
    id: "usage",
    label: "Usage",
    path: "/usage",
    line: "Which reports are opened, day by day, and the standard reports nobody opens.",
    alt: "Usage: reports opened per day over four weeks, and the standard reports opened least.",
  },
] as const

/** How long a screen stays before the next one, while nobody has picked one. */
const DWELL_MS = 6500

export function Tour({ theme }: { theme: Theme }) {
  const [index, setIndex] = React.useState(0)
  const [playing, setPlaying] = React.useState(true)
  const [hovered, setHovered] = React.useState(false)
  const ref = React.useRef<HTMLDivElement>(null)
  const inView = useInView(ref, { margin: "0px 0px -30% 0px" })
  const tabs = React.useRef<(HTMLButtonElement | null)[]>([])
  const screen = SCREENS[index]!
  const running = playing && inView && !hovered && !motionIsOff()

  React.useEffect(() => {
    if (!running) return
    const timer = window.setTimeout(() => setIndex((i) => (i + 1) % SCREENS.length), DWELL_MS)
    return () => window.clearTimeout(timer)
  }, [running, index])

  // The next screen is fetched while this one shows, so a change never waits on the network.
  React.useEffect(() => {
    const next = SCREENS[(index + 1) % SCREENS.length]!
    const img = new Image()
    img.src = image(next.id, theme)
  }, [index, theme])

  const pick = (i: number, focus = false) => {
    setPlaying(false)
    setIndex(i)
    if (focus) tabs.current[i]?.focus()
  }

  const onKeyDown = (event: React.KeyboardEvent) => {
    const step = { ArrowDown: 1, ArrowRight: 1, ArrowUp: -1, ArrowLeft: -1 }[event.key]
    if (step) {
      event.preventDefault()
      pick((index + step + SCREENS.length) % SCREENS.length, true)
    } else if (event.key === "Home" || event.key === "End") {
      event.preventDefault()
      pick(event.key === "Home" ? 0 : SCREENS.length - 1, true)
    }
  }

  return (
    <section id="tour" aria-labelledby="tour-heading" className="scroll-mt-16 pb-24 lg:pb-36">
      <div className="grid gap-6 px-5 sm:px-8 lg:grid-cols-[minmax(0,6fr)_minmax(0,5fr)] lg:items-end lg:gap-16 lg:px-12">
        <h2 id="tour-heading" className="max-w-[16ch] type-headline">
          Not a mock-up. <strong className="font-semibold">This is the product.</strong>
        </h2>
        <p className="max-w-[48ch] type-lead text-ink-soft">
          Each screen is the PBI-Ops admin UI running the demo fleet that ships with it: 500 invented customers, 560
          workspaces and 50,641 reports. Pick one, or let it play.
        </p>
      </div>

      <div
        ref={ref}
        onMouseEnter={() => setHovered(true)}
        onMouseLeave={() => setHovered(false)}
        className="dot-grid mt-12 grid gap-8 bg-field-blue px-5 py-8 text-field-ink sm:px-8 sm:py-10 lg:mt-16 lg:grid-cols-[17rem_minmax(0,1fr)] lg:gap-10 lg:py-14 lg:px-12"
      >
        <div
          role="tablist"
          aria-label="Screens"
          aria-orientation="vertical"
          onKeyDown={onKeyDown}
          className="-mx-5 flex gap-1 overflow-x-auto px-5 [scrollbar-width:none] sm:-mx-8 sm:px-8 lg:mx-0 lg:flex-col lg:overflow-visible lg:px-0"
        >
          {SCREENS.map((s, i) => {
            const active = i === index
            return (
              <button
                key={s.id}
                ref={(el) => {
                  tabs.current[i] = el
                }}
                type="button"
                role="tab"
                id={`tour-tab-${s.id}`}
                aria-selected={active}
                aria-controls="tour-panel"
                tabIndex={active ? 0 : -1}
                onClick={() => pick(i)}
                className={cn(
                  "relative shrink-0 overflow-hidden text-left transition-colors duration-(--dur-fast) focus-visible:outline-field-ink",
                  "px-3.5 py-2 lg:px-4 lg:py-3",
                  active ? "bg-paper text-ink" : "hover:bg-field-ink/8"
                )}
              >
                <span className="block type-ui font-semibold whitespace-nowrap">{s.label}</span>
                {active ? <span className="mt-1 block type-caption text-ink-soft max-lg:hidden">{s.line}</span> : null}
                {active && running ? (
                  <span
                    key={`${s.id}-${index}`}
                    aria-hidden
                    className="absolute inset-x-0 bottom-0 h-0.5 origin-left bg-ink"
                    style={{ animation: `tour-progress ${DWELL_MS}ms linear both` }}
                  />
                ) : null}
              </button>
            )
          })}
        </div>

        <Reveal y={24} className="min-w-0">
          <figure
            id="tour-panel"
            role="tabpanel"
            aria-labelledby={`tour-tab-${screen.id}`}
            className="overflow-hidden rounded-md bg-rail shadow-float lg:mx-auto lg:w-1/2"
          >
            <div className="flex h-9 items-center gap-3 border-b border-rail-line px-4">
              <span aria-hidden className="flex gap-1.5">
                <span className="size-2 bg-rail-line" />
                <span className="size-2 bg-rail-line" />
                <span className="size-2 bg-brand" />
              </span>
              <span className="min-w-0 truncate font-mono type-label font-normal text-rail-muted">
                localhost:8080{screen.path}
              </span>
              <span className="ml-auto shrink-0 font-mono type-label font-normal text-rail-muted max-sm:hidden">Demo fleet</span>
            </div>
            <img
              key={`${screen.id}-${theme}`}
              src={image(screen.id, theme)}
              alt={screen.alt}
              width={1440}
              height={900}
              className="block aspect-[1440/900] w-full bg-paper object-cover object-left-top motion-safe:animate-[tour-in_var(--dur-scene)_var(--ease-out)_both]"
            />
            <figcaption className="border-t border-rail-line px-4 py-3 type-caption text-rail-muted lg:hidden">{screen.line}</figcaption>
          </figure>
        </Reveal>
      </div>

      <p className="mt-6 px-5 type-caption text-ink-muted sm:px-8 lg:px-12">
        The demo fleet needs no Power BI and sends nothing to Microsoft.{" "}
        <a href={`${DOCS_URL}/getting-started#the-demo-fleet`} className="text-ink underline">
          Try it on your machine
        </a>
        .
      </p>
    </section>
  )
}
