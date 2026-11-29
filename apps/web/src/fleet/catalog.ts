import type { CatalogItem, CatalogKind } from "@pbi-ops/api-client"

export const KIND: Record<CatalogKind, { one: string; many: string }> = {
  PaginatedReport: { one: "Paginated report", many: "Paginated reports" },
  PowerBiReport: { one: "Power BI report", many: "Power BI reports" },
  SemanticModel: { one: "Semantic model", many: "Semantic models" },
}

export const KINDS = ["PaginatedReport", "PowerBiReport", "SemanticModel"] as const satisfies readonly CatalogKind[]

/** A date as "Dec 21, 2025", held together so a line never breaks in the middle of it. */
export function day(value: string) {
  return new Date(value + "T00:00:00").toLocaleDateString("en", { dateStyle: "medium" }).replaceAll(" ", "\u00a0")
}

/** How the copies of a report are spread over time, in a few words. Dates suggest, they do not prove. */
export function spread(item: Pick<CatalogItem, "distinctDays" | "commonDay" | "commonDayCustomers" | "customers">) {
  if (!item.commonDay || item.distinctDays === 0) return null
  if (item.distinctDays === 1) return `All changed on ${day(item.commonDay)}`
  return `${item.distinctDays} different days; ${item.commonDayCustomers.toLocaleString("en")} of ${item.customers.toLocaleString("en")} on ${day(item.commonDay)}`
}
