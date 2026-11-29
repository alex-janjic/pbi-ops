import type { CustomerSummary, HealthStatus } from "@pbi-ops/api-client"
import type { FleetStatus } from "@pbi-ops/ui"

/** How a customer's health is drawn: the design system's state for it, and the word used for it. */
export const HEALTH: Record<HealthStatus, { status: FleetStatus; label: string }> = {
  Healthy: { status: "healthy", label: "Healthy" },
  Warning: { status: "warning", label: "Warning" },
  Unhealthy: { status: "unhealthy", label: "Unhealthy" },
  Unknown: { status: "unknown", label: "Unknown" },
}

export const HEALTH_ORDER: HealthStatus[] = ["Unhealthy", "Unknown", "Warning", "Healthy"]

/** The reasons as one sentence, or what "healthy" was judged on. */
export function reasonText(customer: Pick<CustomerSummary, "status" | "reasons">) {
  return customer.reasons.length > 0 ? customer.reasons.map((x) => x.text).join(" ") : "Reports are there and the last refreshes completed."
}

export function when(value: string | null | undefined) {
  return value ? new Date(value).toLocaleString("en", { dateStyle: "medium", timeStyle: "short" }) : "None on record"
}
