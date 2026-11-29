import { cn } from "@pbi-ops/ui"
import { ArrowLeftIcon, ArrowRightIcon, ChevronDownIcon, PencilIcon } from "lucide-react"
import * as React from "react"
import { docs, type DocPage } from "virtual:pbi-ops-docs"
import { REPO_URL } from "../config"

/** The guides in the order a newcomer reads them, in four groups. A guide missing here is listed last. */
const GROUPS: { title: string; slugs: string[] }[] = [
  { title: "Start", slugs: ["getting-started", "connecting", "security"] },
  { title: "Run the fleet", slugs: ["changes", "freshness", "usage", "subscriptions", "alerts", "tenants", "signing-in"] },
  { title: "Connect other systems", slugs: ["host-api", "webhooks", "cli", "mcp"] },
  { title: "Operate it", slugs: ["configuration", "operations", "kubernetes"] },
]

const BY_SLUG = new Map(docs.map((d) => [d.slug, d]))

const SECTIONS = (() => {
  const listed = new Set(GROUPS.flatMap((g) => g.slugs))
  const groups = GROUPS.map((g) => ({ title: g.title, pages: g.slugs.map((s) => BY_SLUG.get(s)).filter((d): d is DocPage => !!d) }))
  const rest = docs.filter((d) => d.slug && !listed.has(d.slug))
  if (rest.length) groups.push({ title: "More", pages: rest })
  return groups
})()

const ORDER = SECTIONS.flatMap((g) => g.pages)

function groupOf(slug: string) {
  return SECTIONS.find((g) => g.pages.some((p) => p.slug === slug))?.title
}

/* --------------------------------- Sidebar --------------------------------- */

function GuideList({ current, onPick }: { current: string | null; onPick?: () => void }) {
  return (
    <nav aria-label="Guides" className="flex flex-col gap-7">
      <a
        href="/docs"
        onClick={onPick}
        aria-current={current === "" ? "page" : undefined}
        className={cn(
          "font-mono type-caption hover:text-ink",
          current === "" ? "font-medium text-ink" : "text-ink-soft"
        )}
      >
        Overview
      </a>
      {SECTIONS.map((group) => (
        <div key={group.title} className="flex flex-col gap-2.5">
          <h2 className="font-mono type-label font-normal text-ink-muted">{group.title}</h2>
          <ul className="flex flex-col border-l border-line">
            {group.pages.map((page) => {
              const active = page.slug === current
              return (
                <li key={page.slug}>
                  <a
                    href={`/docs/${page.slug}`}
                    onClick={onPick}
                    aria-current={active ? "page" : undefined}
                    className={cn(
                      "-ml-px flex border-l-2 py-1.5 pl-3.5 type-ui transition-colors duration-(--dur-fast)",
                      active ? "border-ink font-medium text-ink" : "border-transparent text-ink-soft hover:border-line-strong hover:text-ink"
                    )}
                  >
                    {page.title}
                  </a>
                </li>
              )
            })}
          </ul>
        </div>
      ))}
    </nav>
  )
}

/* ------------------------------ On this page ------------------------------- */

function useActiveHeading(ids: string[]) {
  const [active, setActive] = React.useState<string | null>(ids[0] ?? null)
  React.useEffect(() => {
    if (!ids.length) return
    const elements = ids.map((id) => document.getElementById(id)).filter((el): el is HTMLElement => !!el)
    // The heading in charge is the last one that has passed the top quarter of the window.
    const onScroll = () => {
      const line = window.innerHeight * 0.25
      let current = elements[0]?.id ?? null
      for (const el of elements) if (el.getBoundingClientRect().top <= line) current = el.id
      setActive(current)
    }
    onScroll()
    window.addEventListener("scroll", onScroll, { passive: true })
    return () => window.removeEventListener("scroll", onScroll)
  }, [ids])
  return active
}

function OnThisPage({ page }: { page: DocPage }) {
  const headings = page.headings.filter((h) => h.depth === 2)
  const ids = React.useMemo(() => headings.map((h) => h.id), [headings])
  const active = useActiveHeading(ids)
  if (headings.length < 2) return null
  return (
    <nav aria-label="On this page" className="flex flex-col gap-3">
      <h2 className="font-mono type-label font-normal text-ink-muted">On this page</h2>
      <ul className="flex flex-col gap-2">
        {headings.map((h) => (
          <li key={h.id}>
            <a
              href={`#${h.id}`}
              className={cn(
                "block type-caption transition-colors duration-(--dur-fast) hover:text-ink",
                active === h.id ? "font-medium text-ink" : "text-ink-muted"
              )}
            >
              {h.text}
            </a>
          </li>
        ))}
      </ul>
    </nav>
  )
}

/* --------------------------------- Article --------------------------------- */

/** Copy buttons on code blocks, handled once for the whole article. */
function useCopyButtons(ref: React.RefObject<HTMLElement | null>, key: string) {
  React.useEffect(() => {
    const root = ref.current
    if (!root) return
    const onClick = (event: MouseEvent) => {
      const button = (event.target as Element).closest<HTMLButtonElement>("button[data-copy]")
      if (!button) return
      const code = button.closest(".doc-code")?.querySelector("code")?.textContent ?? ""
      void navigator.clipboard?.writeText(code)
      button.textContent = "Copied"
      button.dataset.copied = ""
      window.setTimeout(() => {
        button.textContent = "Copy"
        delete button.dataset.copied
      }, 1400)
    }
    root.addEventListener("click", onClick)
    return () => root.removeEventListener("click", onClick)
  }, [ref, key])
}

function PrevNext({ slug }: { slug: string }) {
  const i = ORDER.findIndex((p) => p.slug === slug)
  const prev = i > 0 ? ORDER[i - 1] : null
  const next = i >= 0 && i < ORDER.length - 1 ? ORDER[i + 1] : null
  return (
    <nav aria-label="Previous and next guide" className="mt-16 grid gap-px border-y border-line bg-line sm:grid-cols-2">
      {prev ? (
        <a href={`/docs/${prev.slug}`} className="group flex flex-col gap-1 bg-paper py-5 sm:pr-6">
          <span className="inline-flex items-center gap-1.5 font-mono type-label font-normal text-ink-muted">
            <ArrowLeftIcon aria-hidden className="size-3.5 transition-transform duration-(--dur-fast) group-hover:-translate-x-0.5" />
            Previous
          </span>
          <span className="type-subtitle group-hover:underline">{prev.title}</span>
        </a>
      ) : (
        <span className="bg-paper" />
      )}
      {next ? (
        <a href={`/docs/${next.slug}`} className="group flex flex-col items-end gap-1 bg-paper py-5 text-right sm:pl-6">
          <span className="inline-flex items-center gap-1.5 font-mono type-label font-normal text-ink-muted">
            Next
            <ArrowRightIcon aria-hidden className="size-3.5 transition-transform duration-(--dur-fast) group-hover:translate-x-0.5" />
          </span>
          <span className="type-subtitle group-hover:underline">{next.title}</span>
        </a>
      ) : null}
    </nav>
  )
}

function Article({ page }: { page: DocPage }) {
  const ref = React.useRef<HTMLDivElement>(null)
  useCopyButtons(ref, page.slug)
  const group = groupOf(page.slug)

  return (
    <article className="min-w-0">
      <header className="flex flex-col gap-3 border-b border-line pb-8">
        <p className="font-mono type-caption text-ink-muted">
          <a href="/docs" className="hover:text-ink hover:underline">
            Docs
          </a>
          {group ? <span> / {group}</span> : null}
        </p>
        <h1 className="type-headline">{page.title}</h1>
        <a
          href={`${REPO_URL}/edit/main/docs/${page.file}`}
          rel="noopener"
          className="inline-flex w-fit items-center gap-1.5 type-caption text-ink-muted hover:text-ink hover:underline"
        >
          <PencilIcon aria-hidden className="size-3.5" />
          Improve this page on GitHub
        </a>
      </header>
      <div ref={ref} className="doc-prose mt-8" dangerouslySetInnerHTML={{ __html: page.html }} />
      <PrevNext slug={page.slug} />
    </article>
  )
}

/* ---------------------------------- Index ---------------------------------- */

function Overview() {
  return (
    <article className="min-w-0">
      <header className="flex flex-col gap-4 border-b border-line pb-10">
        <h1 className="max-w-[16ch] type-display">
          Documentation. <strong className="font-semibold">Plain and complete.</strong>
        </h1>
        <p className="max-w-[60ch] type-lead text-ink-soft">
          How to run PBI-Ops, connect it to your Power BI, and use every screen and API. Every page here is a file in
          the repository's <code className="type-data">docs</code> folder, so the documentation changes with the
          product.
        </p>
      </header>
      <div className="mt-12 flex flex-col gap-14">
        {SECTIONS.map((group) => (
          <section key={group.title} aria-labelledby={`group-${group.title}`}>
            <h2 id={`group-${group.title}`} className="type-title">
              {group.title}
            </h2>
            <ul className="mt-5 grid gap-px border-y border-line bg-line md:grid-cols-2">
              {group.pages.map((page) => (
                <li key={page.slug} className="bg-paper md:odd:pr-8 md:even:pl-8 md:odd:last:col-span-2">
                  <a href={`/docs/${page.slug}`} className="group flex h-full flex-col gap-1.5 py-5">
                    <span className="inline-flex items-center gap-2 type-subtitle">
                      <span className="group-hover:underline">{page.title}</span>
                      <ArrowRightIcon aria-hidden className="size-4 text-ink-muted transition-transform duration-(--dur-fast) group-hover:translate-x-0.5" />
                    </span>
                    <span className="line-clamp-3 max-w-[56ch] type-ui text-ink-soft">{page.summary}</span>
                  </a>
                </li>
              ))}
            </ul>
          </section>
        ))}
      </div>
    </article>
  )
}

function Missing() {
  return (
    <article className="flex min-w-0 flex-col items-start gap-4">
      <h1 className="type-headline">No guide by that name.</h1>
      <p className="max-w-[52ch] type-lead text-ink-soft">It may have been renamed. Every guide is listed in the overview.</p>
      <a href="/docs" className="type-ui font-medium underline">
        Open the overview
      </a>
    </article>
  )
}

/* ---------------------------------- Page ----------------------------------- */

export function DocsPage({ path }: { path: string }) {
  const slug = path.replace(/^\/docs\/?/, "").replace(/\/+$/, "")
  const page = slug ? BY_SLUG.get(slug) : undefined
  const [menu, setMenu] = React.useState(false)

  React.useEffect(() => {
    document.title = page ? `${page.title} · PBI-Ops documentation` : slug ? "Not found · PBI-Ops documentation" : "PBI-Ops documentation"
    setMenu(false)
  }, [page, slug])

  // A link from elsewhere straight to a section lands on it once the page is drawn.
  React.useEffect(() => {
    const hash = window.location.hash.slice(1)
    if (hash) document.getElementById(decodeURIComponent(hash))?.scrollIntoView()
  }, [slug])

  const current = slug ? (page ? slug : null) : ""

  return (
    <div className="grid grid-cols-1 gap-10 px-5 pt-8 pb-24 sm:px-8 lg:grid-cols-[14rem_minmax(0,1fr)] lg:gap-14 lg:px-12 lg:pt-14 xl:grid-cols-[14rem_minmax(0,1fr)_13rem]">
      <aside className="lg:sticky lg:top-24 lg:max-h-[calc(100svh-7rem)] lg:self-start lg:overflow-y-auto lg:pb-8">
        <div className="lg:hidden">
          <button
            type="button"
            aria-expanded={menu}
            aria-controls="docs-guides"
            onClick={() => setMenu((v) => !v)}
            className="flex h-11 w-full items-center justify-between border border-line-strong px-4 type-ui font-medium"
          >
            {page ? page.title : "All guides"}
            <ChevronDownIcon aria-hidden className={cn("size-4 transition-transform duration-(--dur-fast)", menu && "rotate-180")} />
          </button>
          {menu ? (
            <div id="docs-guides" className="border-x border-b border-line-strong px-4 py-5">
              <GuideList current={current} onPick={() => setMenu(false)} />
            </div>
          ) : null}
        </div>
        <div className="max-lg:hidden">
          <GuideList current={current} />
        </div>
      </aside>

      <div className="min-w-0 max-w-[46rem]">{page ? <Article page={page} /> : slug ? <Missing /> : <Overview />}</div>

      {page ? (
        <aside className="max-xl:hidden xl:sticky xl:top-24 xl:self-start">
          <OnThisPage page={page} />
        </aside>
      ) : null}
    </div>
  )
}
