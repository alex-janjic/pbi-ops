import * as React from "react"
import { isDocsPath, useLinkInterception, usePath } from "./router"
import { Architecture, Closing, Footer, Principles, Roadmap } from "./sections/bottom"
import { Capabilities, Lifecycle, QuickStart } from "./sections/middle"
import { Header, Hero, Personas, Statement, type Theme } from "./sections/top"
import { Tour } from "./sections/tour"

const KEY = "pbi-ops-theme"

function useTheme() {
  const [theme, setTheme] = React.useState<Theme>(() =>
    document.documentElement.classList.contains("dark") ? "dark" : "light"
  )
  React.useEffect(() => {
    document.documentElement.classList.toggle("dark", theme === "dark")
    try {
      localStorage.setItem(KEY, theme)
    } catch {
      // Storage can be unavailable; the theme still applies for this visit.
    }
  }, [theme])
  return [theme, setTheme] as const
}

// The guides are a page of their own; the landing page does not carry them.
const DocsPage = React.lazy(() => import("./docs/docs-page").then((m) => ({ default: m.DocsPage })))

const LANDING_TITLE = document.title

export function Site() {
  const [theme, setTheme] = useTheme()
  const path = usePath()
  const docs = isDocsPath(path)
  useLinkInterception()

  React.useEffect(() => {
    if (!docs) document.title = LANDING_TITLE
  }, [docs])

  return (
    <>
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:fixed focus:top-3 focus:left-3 focus:z-50 focus:bg-brand focus:px-3 focus:py-2 focus:type-ui focus:font-medium focus:text-brand-ink"
      >
        Skip to content
      </a>
      <Header theme={theme} onTheme={setTheme} page={docs ? "docs" : "home"} />
      <main id="main">
        {docs ? (
          <React.Suspense fallback={<div className="min-h-[60svh]" />}>
            <DocsPage path={path} />
          </React.Suspense>
        ) : (
          <>
            <Hero />
            <Statement />
            <Tour theme={theme} />
            <Personas />
            <Lifecycle />
            <Capabilities />
            <QuickStart />
            <Architecture />
            <Principles />
            <Roadmap />
            <Closing />
          </>
        )}
      </main>
      <Footer />
    </>
  )
}
