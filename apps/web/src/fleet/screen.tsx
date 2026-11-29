import { cn, EmptyState, Skeleton } from "@pbi-ops/ui"
import { Link } from "@tanstack/react-router"
import { ServerOffIcon } from "lucide-react"
import type * as React from "react"

/** The frame every fleet-wide screen shares: a title, one sentence, then the content or why there is none. */
export function Screen({
  title,
  lead,
  state,
  children,
}: {
  title: string
  lead: string
  state: "loading" | "error" | "ready"
  children: React.ReactNode
}) {
  return (
    <div className="flex flex-col gap-8 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-col gap-1.5">
        <h1 className="type-title">{title}</h1>
        <p className="max-w-[66ch] type-ui text-ink-soft">{lead}</p>
      </header>
      {state === "loading" ? (
        <Skeleton className="h-64 w-full max-w-6xl" />
      ) : state === "error" ? (
        <EmptyState icon={ServerOffIcon} tone="critical" title={`Could not read ${title.toLowerCase()}`} className="max-w-3xl">
          The server did not answer. Reload the page to try again.
        </EmptyState>
      ) : (
        children
      )}
    </div>
  )
}

/** A row of plain figures. Used where a few numbers sum up a screen. */
export function Figures({ figures }: { figures: { label: string; value: number; tone?: "attention" | "critical" }[] }) {
  return (
    <dl className="flex flex-wrap gap-x-10 gap-y-3">
      {figures.map((figure) => (
        <div key={figure.label} className="flex flex-col">
          <dt className="type-caption text-ink-muted">{figure.label}</dt>
          <dd
            className={
              figure.value > 0 && figure.tone === "critical"
                ? "type-title text-critical-fg"
                : figure.value > 0 && figure.tone === "attention"
                  ? "type-title text-attention-fg"
                  : "type-title"
            }
            data-numeric
          >
            {figure.value.toLocaleString("en")}
          </dd>
        </div>
      ))}
    </dl>
  )
}

export function CustomerLink({ customer }: { customer: { id: string; name: string } | null | undefined }) {
  return customer ? (
    <Link
      to="/customers/$customerId"
      params={{ customerId: customer.id }}
      className="text-blue underline underline-offset-4 hover:text-blue-deep"
    >
      {customer.name}
    </Link>
  ) : (
    <span className="text-ink-muted">No customer</span>
  )
}

/*
 * Table cells do not wrap, so a number never breaks across lines. Prose and
 * long machine strings must opt in to wrapping, inside a box of their own:
 * a width set on the cell itself is ignored by the table, which then either
 * lets the text run over its neighbours or squeezes it to one letter a line.
 */

/** A sentence inside a table cell: wraps at a readable measure. */
export function CellText({ children, className }: { children: React.ReactNode; className?: string }) {
  return <div className={cn("max-w-[46ch] min-w-[24ch] whitespace-normal", className)}>{children}</div>
}

/** Where a connection points. A connection string is cut down to its server and database; the whole string stays on hover. */
function target(path: string) {
  const parts = path.split(";").map((x) => x.trim()).filter(Boolean)
  const named = new Map(parts.filter((x) => x.includes("=")).map((x) => [x.slice(0, x.indexOf("=")).toLowerCase(), x.slice(x.indexOf("=") + 1)]))
  const server = named.get("server") ?? named.get("host")
  return server ? [server, named.get("database")].filter((x): x is string => Boolean(x)) : parts
}

/** A server, a database or a connection string in a table cell: breaks between its parts, never letter by letter. */
export function PointsAt({ value, className }: { value: string | null | undefined; className?: string }) {
  if (!value) return <span className="text-ink-muted">Not known</span>
  const parts = value.includes(" · ") ? value.split(" · ") : target(value)
  return (
    <div title={value} className={cn("flex max-w-[52ch] min-w-[26ch] flex-col type-data whitespace-normal text-ink-soft", className)}>
      {parts.map((part, i) => (
        <span key={i} className="break-words">
          {part}
        </span>
      ))}
    </div>
  )
}

export function Sheet({ children }: { children: React.ReactNode }) {
  return <div className="max-w-6xl overflow-x-auto rounded-md border border-line bg-surface">{children}</div>
}
