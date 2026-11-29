import type { components } from "@pbi-ops/api-client"
import { cn } from "@pbi-ops/ui"

export type Freshness = components["schemas"]["FreshnessResponse"]

/** Hours as a person says them: "40 minutes", "5 hours", "3 days". */
export function age(hours: number) {
  if (hours < 1) return `${Math.max(1, Math.round(hours * 60))} minutes`
  if (hours < 1.5) return "1 hour"
  if (hours < 48) return `${Math.round(hours)} hours`
  return `${Math.round(hours / 24)} days`
}

/** A promise in words: "24 hours", "3 days". */
export function promise(hours: number) {
  return hours % 24 === 0 && hours >= 48 ? `${hours / 24} days` : hours === 1 ? "1 hour" : `${hours} hours`
}

export function asOf(value: string) {
  return new Date(value).toLocaleString("en", { month: "short", day: "numeric", hour: "numeric", minute: "2-digit" })
}

export function percent(share: number) {
  return `${(Math.floor(share * 1000) / 10).toLocaleString("en", { maximumFractionDigits: 1 })}%`
}

/**
 * How old a customer's data is, in a line. Older than promised is said in the attention colour and in words, so it
 * never rests on colour alone.
 */
export function FreshnessText({ freshness, className }: { freshness: Freshness | null | undefined; className?: string }) {
  if (!freshness || freshness.status === "NotApplicable") {
    return <span className={cn("text-ink-muted", className)}>Reads live</span>
  }

  if (freshness.status === "Unknown" || freshness.ageHours == null) {
    return <span className={cn("text-ink-muted", className)}>Not known yet</span>
  }

  return (
    <span className={cn(freshness.status === "Stale" ? "text-attention-fg" : "text-ink-soft", className)}>
      {age(freshness.ageHours)} old{freshness.status === "Stale" ? ", older than promised" : ""}
    </span>
  )
}
