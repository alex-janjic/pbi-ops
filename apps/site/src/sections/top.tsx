import { Button, cn, Marquee, Reveal, ScrubText, Wordmark } from "@pbi-ops/ui"
import { ArrowRightIcon, MenuIcon, MoonIcon, StarIcon, SunIcon, XIcon } from "lucide-react"
import * as React from "react"
import { DOCS_URL, REPO_URL, VERSION } from "../config"
import { HeroFleet } from "./hero-fleet"

export type Theme = "light" | "dark"

const LINKS = [
  { href: "/#tour", label: "Tour" },
  { href: "/#lifecycle", label: "Lifecycle" },
  { href: "/#capabilities", label: "Capabilities" },
  { href: "/#quickstart", label: "Quick start" },
  { href: "/#roadmap", label: "Roadmap" },
  { href: DOCS_URL, label: "Docs" },
]

/** On the landing page a section link stays an anchor, so the browser scrolls to it without leaving the page. */
function linkFor(href: string, page: "home" | "docs") {
  return page === "home" && href.startsWith("/#") ? href.slice(1) : href
}

export function GitHubMark({ className }: { className?: string }) {
  return (
    <svg viewBox="0 0 16 16" fill="currentColor" aria-hidden className={cn("size-4", className)}>
      <path d="M8 0C3.58 0 0 3.58 0 8c0 3.54 2.29 6.53 5.47 7.59.4.07.55-.17.55-.38 0-.19-.01-.82-.01-1.49-2.01.37-2.53-.49-2.69-.94-.09-.23-.48-.94-.82-1.13-.28-.15-.68-.52-.01-.53.63-.01 1.08.58 1.23.82.72 1.21 1.87.87 2.33.66.07-.52.28-.87.51-1.07-1.78-.2-3.64-.89-3.64-3.95 0-.87.31-1.59.82-2.15-.08-.2-.36-1.02.08-2.12 0 0 .67-.21 2.2.82.64-.18 1.32-.27 2-.27s1.36.09 2 .27c1.53-1.04 2.2-.82 2.2-.82.44 1.1.16 1.92.08 2.12.51.56.82 1.27.82 2.15 0 3.07-1.87 3.75-3.65 3.95.29.25.54.73.54 1.48 0 1.07-.01 1.93-.01 2.2 0 .21.15.46.55.38A8.01 8.01 0 0 0 16 8c0-4.42-3.58-8-8-8Z" />
    </svg>
  )
}

/* ------------------------------ Bar and header ----------------------------- */

export function Header({ theme, onTheme, page }: { theme: Theme; onTheme: (t: Theme) => void; page: "home" | "docs" }) {
  const [scrolled, setScrolled] = React.useState(false)
  const [open, setOpen] = React.useState(false)

  React.useEffect(() => {
    const onScroll = () => setScrolled(window.scrollY > 48)
    onScroll()
    window.addEventListener("scroll", onScroll, { passive: true })
    return () => window.removeEventListener("scroll", onScroll)
  }, [])

  return (
    <>
      <p className="bg-rail px-5 py-2 text-center type-caption text-rail-fg">
        PBI-Ops {VERSION} is out: open source under Apache-2.0 and ready to run on your own estate.{" "}
        <a href={DOCS_URL} className="underline hover:text-brand focus-visible:outline-brand">
          Read the docs
        </a>
      </p>

      <header
        className={cn(
          "sticky top-0 z-40 border-b bg-paper transition-[border-color] duration-(--dur-base)",
          scrolled || open || page === "docs" ? "border-line" : "border-transparent"
        )}
      >
        <div className="flex h-16 items-center justify-between gap-6 px-5 sm:px-8 lg:px-12">
          <a href={page === "home" ? "#top" : "/"} aria-label="PBI-Ops, home">
            <Wordmark className="type-subtitle" />
          </a>

          <nav aria-label="Page" className="hidden lg:block">
            <ul className="flex items-center gap-8">
              {LINKS.map((link) => (
                <li key={link.href}>
                  <a
                    href={linkFor(link.href, page)}
                    aria-current={page === "docs" && link.href === DOCS_URL ? "page" : undefined}
                    className="font-mono type-caption text-ink-soft transition-colors hover:text-ink aria-[current=page]:text-ink aria-[current=page]:underline"
                  >
                    {link.label}
                  </a>
                </li>
              ))}
            </ul>
          </nav>

          <div className="flex items-center gap-1.5">
            <Button
              variant="ghost"
              size="icon"
              aria-label={theme === "dark" ? "Switch to light theme" : "Switch to dark theme"}
              onClick={() => onTheme(theme === "dark" ? "light" : "dark")}
            >
              {theme === "dark" ? <SunIcon aria-hidden /> : <MoonIcon aria-hidden />}
            </Button>
            <Button asChild className="max-sm:hidden">
              <a href={REPO_URL}>
                <GitHubMark />
                GitHub
              </a>
            </Button>
            <Button
              variant="ghost"
              size="icon"
              className="lg:hidden"
              aria-expanded={open}
              aria-controls="site-menu"
              aria-label={open ? "Close menu" : "Open menu"}
              onClick={() => setOpen((v) => !v)}
            >
              {open ? <XIcon aria-hidden /> : <MenuIcon aria-hidden />}
            </Button>
          </div>
        </div>

        {open ? (
          <nav id="site-menu" aria-label="Page" className="border-t border-line px-5 py-3 sm:px-8 lg:hidden">
            <ul className="flex flex-col">
              {LINKS.map((link) => (
                <li key={link.href}>
                  <a href={linkFor(link.href, page)} onClick={() => setOpen(false)} className="flex h-11 items-center font-mono type-ui">
                    {link.label}
                  </a>
                </li>
              ))}
              <li>
                <a href={REPO_URL} className="flex h-11 items-center gap-2 font-mono type-ui">
                  <GitHubMark />
                  GitHub
                </a>
              </li>
            </ul>
          </nav>
        ) : null}
      </header>
    </>
  )
}

/* ----------------------------------- Hero ---------------------------------- */

export function Hero() {
  return (
    <section id="top" className="grid grid-cols-1 lg:min-h-[calc(100svh-6.25rem)] lg:grid-cols-[minmax(0,5fr)_minmax(0,6fr)]">
      <div className="flex flex-col justify-between gap-8 px-5 pt-8 pb-8 sm:px-8 sm:pt-12 lg:gap-12 lg:px-12 lg:py-16">
        {/* CSS entrances here, not scroll-triggered ones: the first viewport must never wait on an observer. */}
        <h1 className="max-w-[11ch] animate-rise type-display">
          One release. <strong className="font-semibold">Five hundred workspaces.</strong>
        </h1>

        <div className="flex animate-rise flex-col items-start gap-6 [animation-delay:140ms] lg:gap-8">
          <p className="max-w-[40ch] type-body text-ink-soft sm:type-lead">
            PBI-Ops is the open-source control plane for Power BI at scale.{" "}
            <span className="max-sm:hidden">
              Provision, deploy, monitor and maintain reports and workspaces across hundreds of customers from one
              place.
            </span>
          </p>
          <div className="flex w-full flex-wrap gap-3">
            <Button asChild size="lg" data-action="primary" className="max-sm:flex-1 max-sm:px-4">
              <a href={REPO_URL}>
                <StarIcon aria-hidden />
                Star on GitHub
              </a>
            </Button>
            <Button asChild size="lg" variant="outline" className="max-sm:flex-1 max-sm:px-4">
              <a href="#quickstart">
                <span className="max-sm:hidden">See the quick start</span>
                <span className="sm:hidden">Quick start</span>
                <ArrowRightIcon aria-hidden className="max-sm:hidden" />
              </a>
            </Button>
          </div>
          <ul className="flex flex-wrap gap-x-5 gap-y-1 font-mono type-caption text-ink-muted max-sm:hidden">
            <li>
              <a href={`${REPO_URL}/blob/main/LICENSE`} className="hover:text-ink hover:underline">
                Apache-2.0
              </a>
            </li>
            <li>Self-hosted</li>
            <li>Your Microsoft tenant</li>
            <li>Docker or Kubernetes</li>
          </ul>
        </div>
      </div>

      {/* Deploy's field. The sheet inside runs off the right and bottom edges. */}
      <div className="dot-grid flex items-end bg-field-yellow pt-8 pl-5 sm:pt-12 sm:pl-10 lg:pt-20 lg:pl-14">
        <HeroFleet />
      </div>
    </section>
  )
}

/* -------------------------------- Statement -------------------------------- */

const SYMPTOMS = [
  {
    title: "One workspace per customer",
    body: "Each with its own reports, semantic models, data sources, credentials, refresh schedules and permissions.",
  },
  {
    title: "One change, hundreds of deliveries",
    body: "You fix a report once. Then it has to reach every customer safely, with their own settings intact.",
  },
  {
    title: "No view of the whole",
    body: "Which customers are healthy, outdated, missing a report or blocked by an error? The APIs answer one workspace at a time.",
  },
]

export function Statement() {
  return (
    <section aria-label="The problem" className="px-5 py-24 sm:px-8 lg:px-12 lg:py-40">
      <ScrubText
        as="h2"
        className="max-w-[22ch] type-display"
        segments={[
          { text: "Managing Power BI for 500 customers is not a report-authoring problem." },
          { text: "It is an operations problem.", strong: true },
        ]}
      />
      <div className="mt-16 grid gap-px border-y border-line bg-line md:grid-cols-3 lg:mt-24">
        {SYMPTOMS.map((s, i) => (
          <Reveal key={s.title} delay={i * 0.08} className="flex flex-col gap-2 bg-paper py-7 md:px-7 md:first:pl-0 md:last:pr-0">
            <h3 className="type-subtitle">{s.title}</h3>
            <p className="max-w-[44ch] type-body text-ink-soft">{s.body}</p>
          </Reveal>
        ))}
      </div>
    </section>
  )
}

/* --------------------------------- Personas -------------------------------- */

const PERSONAS = [
  {
    role: "SaaS platform owner",
    goal: "Keep hundreds of customer environments running.",
    lives: ["Fleet health", "Findings", "Rollouts", "Refresh"],
    field: "bg-field-blue",
  },
  {
    role: "Reporting engineer",
    goal: "Publish a standard report once and ship it to every customer.",
    lives: ["Catalog", "Releases", "Plans", "Rollouts"],
    field: "bg-field-yellow",
  },
  {
    role: "Support and operations",
    goal: "Find out why one customer's refresh broke, and fix it.",
    lives: ["Customer page", "Refresh", "Repair plans", "Audit log"],
    field: "bg-field-teal",
  },
  {
    role: "DevOps engineer",
    goal: "Put the fleet in a pipeline, and its reports in your own product.",
    lives: ["Command line", "Host API", "Webhooks", "API keys"],
    field: "bg-field-coral",
  },
  {
    role: "Security administrator",
    goal: "Keep access scoped and review every change.",
    lives: ["Roles", "Single sign-on", "Audit log", "API receipt"],
    field: "bg-mist",
  },
]

export function Personas() {
  return (
    <section aria-labelledby="personas" className="overflow-hidden pb-24 lg:pb-36">
      <h2 id="personas" className="px-5 type-headline sm:px-8 lg:px-12">
        Made for the people <strong className="font-semibold">who run the fleet.</strong>
      </h2>

      <Marquee duration={60} gap="1rem" className="mt-10 lg:mt-14">
        {PERSONAS.map((p) => (
          <article
            key={p.role}
            className={cn("flex min-h-72 w-[20rem] shrink-0 flex-col justify-between gap-8 rounded-md p-6 text-field-ink sm:w-[24rem]", p.field)}
          >
            <div className="flex flex-col gap-2">
              <h3 className="type-title">{p.role}</h3>
              <p className="type-lead text-field-ink-soft">{p.goal}</p>
            </div>
            <ul className="flex flex-wrap gap-1.5">
              {p.lives.map((l) => (
                <li key={l} className="border border-field-ink/25 px-2 py-0.5 type-label">
                  {l}
                </li>
              ))}
            </ul>
          </article>
        ))}
      </Marquee>
    </section>
  )
}
