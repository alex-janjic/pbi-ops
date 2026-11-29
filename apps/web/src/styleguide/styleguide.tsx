import { cn, Toaster, Wordmark } from "@pbi-ops/ui"
import { Link } from "@tanstack/react-router"
import * as React from "react"
import { FleetDemo } from "./fleet-demo"
import { ComponentsSection } from "./sections-components"
import { DashboardSection } from "./sections-dashboard"
import { ColourSection, MotionSection, ShapeSection, TypeSection } from "./sections-foundations"
import { LandingSection } from "./sections-landing"
import { useTheme } from "@/lib/use-theme"
import { ThemeSwitch } from "@/shell/theme-switch"

const NAV = [
  { id: "overview", label: "Overview" },
  { id: "colour", label: "Colour" },
  { id: "type", label: "Type" },
  { id: "shape", label: "Shape and depth" },
  { id: "motion", label: "Motion" },
  { id: "components", label: "Components" },
  { id: "dashboard", label: "Dashboard patterns" },
  { id: "landing", label: "Landing patterns" },
]

function useActiveSection() {
  const [active, setActive] = React.useState("overview")

  React.useEffect(() => {
    const observer = new IntersectionObserver(
      (entries) => {
        for (const entry of entries) if (entry.isIntersecting) setActive(entry.target.id)
      },
      { rootMargin: "-30% 0px -65% 0px" }
    )
    for (const { id } of NAV) {
      const el = document.getElementById(id)
      if (el) observer.observe(el)
    }
    return () => observer.disconnect()
  }, [])

  return active
}

export function Styleguide() {
  const [theme, setTheme] = useTheme()
  const active = useActiveSection()

  return (
    <>
      <a
        href="#overview"
        className="sr-only focus:not-sr-only focus:fixed focus:top-3 focus:left-3 focus:z-50 focus:bg-brand focus:px-3 focus:py-2 focus:type-ui focus:font-medium focus:text-brand-ink"
      >
        Skip to content
      </a>

      <div className="lg:grid lg:grid-cols-[15rem_minmax(0,1fr)]">
        {/* The rail: the shell colour every admin screen shares. */}
        <aside className="sticky top-0 z-40 hidden h-svh flex-col gap-8 bg-rail p-5 text-rail-fg lg:flex">
          <a href="#overview" className="self-start focus-visible:outline-brand">
            <Wordmark className="type-subtitle" />
          </a>

          <nav aria-label="Sections" className="flex-1">
            <ul className="flex flex-col gap-0.5">
              {NAV.map((item) => {
                const on = item.id === active
                return (
                  <li key={item.id}>
                    <a
                      href={`#${item.id}`}
                      aria-current={on ? "location" : undefined}
                      className={cn(
                        "flex h-9 items-center gap-2.5 px-2.5 type-ui transition-colors duration-(--dur-fast) ease-out focus-visible:outline-brand",
                        on ? "bg-rail-active font-medium text-rail-fg" : "text-rail-muted hover:bg-rail-hover hover:text-rail-fg"
                      )}
                    >
                      <span
                        aria-hidden
                        className={cn(
                          "size-2 bg-brand transition-transform duration-(--dur-base) ease-out",
                          on ? "scale-100" : "scale-0"
                        )}
                      />
                      {item.label}
                    </a>
                  </li>
                )
              })}
            </ul>
          </nav>

          <div className="flex flex-col gap-4">
            <ThemeSwitch theme={theme} onChange={setTheme} />
            <Link
              to="/"
              className="self-start type-caption text-rail-muted underline underline-offset-4 hover:text-rail-fg focus-visible:outline-brand"
            >
              Back to the app
            </Link>
            <p className="type-label font-normal text-rail-muted">
              Design system 0.1. An independent project, not affiliated with Microsoft.
            </p>
          </div>
        </aside>

        {/* Below lg the rail folds into a bar with a scrolling section strip. */}
        <header className="sticky top-0 z-40 bg-rail text-rail-fg lg:hidden">
          <div className="flex h-14 items-center justify-between gap-4 px-5">
            <Wordmark className="type-body" />
            <div className="w-40">
              <ThemeSwitch theme={theme} onChange={setTheme} />
            </div>
          </div>
          <nav aria-label="Sections" className="overflow-x-auto border-t border-rail-line">
            <ul className="flex w-max gap-1 px-3 py-1.5">
              {NAV.map((item) => (
                <li key={item.id}>
                  <a
                    href={`#${item.id}`}
                    aria-current={item.id === active ? "location" : undefined}
                    className={cn(
                      "flex h-8 items-center px-2.5 type-caption whitespace-nowrap focus-visible:outline-brand",
                      item.id === active ? "bg-rail-active font-medium text-rail-fg" : "text-rail-muted"
                    )}
                  >
                    {item.label}
                  </a>
                </li>
              ))}
            </ul>
          </nav>
        </header>

        <main className="min-w-0">
          <section id="overview" aria-labelledby="overview-heading" className="px-5 pt-7 pb-16 sm:px-8 sm:pt-10 lg:px-12 lg:pt-14 lg:pb-24">
            <h1 id="overview-heading" className="type-display">
              The PBI-Ops <strong className="font-semibold">design system.</strong>
            </h1>
            <p className="mt-4 max-w-[66ch] type-body text-ink-soft sm:mt-5 sm:type-lead">
              One visual language for the admin UI and the landing page: ink on ivory, square cells, a single yellow
              signal.{" "}
              <span className="max-sm:hidden">
                It was designed around the picture below, a release rolling out across a fleet. Run it.
              </span>
            </p>
            <div className="mt-6 sm:mt-10">
              <FleetDemo />
            </div>
          </section>

          <ColourSection theme={theme} />
          <TypeSection />
          <ShapeSection />
          <MotionSection />
          <ComponentsSection />
          <DashboardSection />
          <LandingSection />

          <footer className="border-t border-line px-5 py-10 type-caption text-ink-muted sm:px-8 lg:px-12">
            <p className="max-w-[80ch]">
              PBI-Ops is an independent open-source project and is not affiliated with, endorsed by or sponsored by
              Microsoft. Power BI, Microsoft Fabric, Azure and Microsoft Entra are trademarks of the Microsoft group of
              companies. All fleet data on this page is simulated.
            </p>
          </footer>
        </main>
      </div>

      <Toaster theme={theme} position="bottom-right" />
    </>
  )
}
