import type { components } from "@pbi-ops/api-client"
import { cn, EmptyState, Tooltip, TooltipContent, TooltipTrigger } from "@pbi-ops/ui"
import { Link } from "@tanstack/react-router"
import { CircleHelpIcon, EyeOffIcon } from "lucide-react"

type Schemas = components["schemas"]
export type UsageCounts = Schemas["UsageCounts"]
export type UsageReading = Schemas["UsageReading"]
export type DayUsage = Schemas["DayUsage"]

/** Opened by someone: in Power BI, in the host product, or to export it. */
export function opened(counts: UsageCounts) {
  return counts.views + counts.embeds + counts.exports
}

/** A day as the server sends it ("2026-11-23"), read as that calendar day wherever the browser is. */
export function day(value: string, style: "short" | "long" = "short") {
  const [y, m, d] = value.split("-").map(Number)
  return new Date(Date.UTC(y, m - 1, d)).toLocaleDateString("en", {
    timeZone: "UTC",
    day: "numeric",
    month: "short",
    ...(style === "long" ? { weekday: "short" } : {}),
  })
}

export function count(value: number, one: string, many: string) {
  return `${value.toLocaleString("en")} ${value === 1 ? one : many}`
}

/** Where the numbers come from, and what is not known yet. Says nothing when four weeks have been read. */
export function ReadingNote({ reading, owner }: { reading: UsageReading; owner?: boolean }) {
  if (!reading.on) {
    return (
      <EmptyState icon={EyeOffIcon} title="Reading the activity log is switched off" className="max-w-3xl">
        Only what PBI-Ops hands out itself is counted: embed tokens and exports. How often reports are
        opened in Power BI is not read.{" "}
        {owner ? (
          <Link to="/system" hash="usage" className="text-blue underline underline-offset-4 hover:text-blue-deep">
            Switch it on in System
          </Link>
        ) : (
          "An owner can switch it on in System."
        )}
      </EmptyState>
    )
  }

  if (reading.daysRead === 0) {
    return (
      <EmptyState icon={CircleHelpIcon} title="The activity log has not been read yet" className="max-w-3xl">
        The next import reads the last four weeks of Power BI's activity log. Until then only what PBI-Ops hands out
        itself is counted.
      </EmptyState>
    )
  }

  if (!reading.complete) {
    return (
      <p className="max-w-[62ch] type-ui text-ink-soft">
        {count(reading.daysRead, "day", "days")} of the last four weeks have been read so far. Until nearly all of them
        are, nothing is called unused.
      </p>
    )
  }

  return null
}

/**
 * Four weeks as one bar a day, oldest first. A bar is how often anything was opened that day. A day whose activity log
 * is not read yet, today always among them, is drawn as a dotted base so it is not mistaken for a day nobody looked.
 */
export function DayStrip({ days, label }: { days: DayUsage[]; label: string }) {
  const peak = Math.max(0, ...days.map((x) => opened(x.counts)))
  const most = Math.max(1, peak)
  const last = days.at(-1)

  return (
    <figure className="flex max-w-3xl flex-col gap-2">
      <figcaption className="flex items-baseline justify-between gap-4 type-caption text-ink-muted">
        <span>{label}</span>
        <span className="whitespace-nowrap">
          {peak === 0 ? (
            "Nothing opened"
          ) : (
            <>
              Most in a day: <span data-numeric>{peak.toLocaleString("en")}</span>
            </>
          )}
        </span>
      </figcaption>
      <div className="flex h-20 items-end gap-0.5 border-b border-line-strong" aria-hidden>
        {days.map((x) => {
          const value = opened(x.counts)
          const unread = !x.read && x.counts.views === 0
          return (
            <Tooltip key={x.day}>
              <TooltipTrigger asChild>
                {/* The whole column answers the pointer, not only the bar: a small day is still easy to point at. */}
                <div className="group flex h-full min-w-0 flex-1 items-end">
                  {value > 0 ? (
                    <div
                      className="w-full rounded-t-[4px] bg-blue transition-opacity duration-(--dur-fast) group-hover:opacity-80"
                      style={{ height: `${Math.max(4, (value / most) * 100)}%` }}
                    />
                  ) : (
                    <div className={cn("w-full", unread ? "border-t-2 border-dotted border-line-strong" : "h-0.5 bg-line")} />
                  )}
                </div>
              </TooltipTrigger>
              <TooltipContent>
                <span className="font-medium">{day(x.day, "long")}</span>
                <br />
                {unread ? "Not read yet" : `Opened ${count(value, "time", "times")}`}
                {x.counts.embeds + x.counts.exports > 0
                  ? ` (${[x.counts.embeds > 0 ? `${x.counts.embeds} in the host product` : null, x.counts.exports > 0 ? `${x.counts.exports} exported` : null].filter(Boolean).join(", ")})`
                  : null}
              </TooltipContent>
            </Tooltip>
          )
        })}
      </div>
      <div className="flex justify-between type-caption text-ink-muted" aria-hidden>
        <span>{days[0] ? day(days[0].day) : null}</span>
        <span>{last ? "Today" : null}</span>
      </div>
      {/* The same numbers as a table, for whoever cannot see the bars. */}
      <table className="sr-only">
        <caption>{label}, by day</caption>
        <thead>
          <tr>
            <th scope="col">Day</th>
            <th scope="col">Times opened</th>
          </tr>
        </thead>
        <tbody>
          {days.map((x) => (
            <tr key={x.day}>
              <th scope="row">{day(x.day, "long")}</th>
              <td>{!x.read && x.counts.views === 0 ? "Not read yet" : opened(x.counts)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </figure>
  )
}
