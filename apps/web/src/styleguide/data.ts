import type { FleetCell } from "@pbi-ops/ui"

/*
 * Simulated fleet. Every name here is invented; nothing describes a real
 * customer. Deterministic, so the styleguide looks the same on every load.
 */

const FIRST = [
  "Alder", "Birch", "Cinder", "Dune", "Ember", "Fjord", "Garnet", "Harbor", "Iris", "Juniper",
  "Kestrel", "Larch", "Marlow", "Nettle", "Orchard", "Pike", "Quarry", "Rowan", "Sable", "Thistle",
  "Umber", "Vale", "Wren", "Yarrow", "Zephyr",
]

const SECOND = [
  "Logistics", "Dental", "Analytics", "Freight", "Clinics", "Supply", "Foods", "Energy", "Outfitters", "Robotics",
  "Insurance", "Hotels", "Pharma", "Motors", "Media", "Retail", "Marine", "Builders", "Labs", "Finance",
]

function mulberry32(seed: number) {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

function shuffled<T>(items: T[], random: () => number) {
  const out = items.slice()
  for (let i = out.length - 1; i > 0; i--) {
    const j = Math.floor(random() * (i + 1))
    ;[out[i], out[j]] = [out[j]!, out[i]!]
  }
  return out
}

export const FROM_VERSION = "1.1.0"
export const TO_VERSION = "1.2.0"

export function buildFleet(): FleetCell[] {
  const random = mulberry32(20261120)
  const names = shuffled(
    FIRST.flatMap((a) => SECOND.map((b) => `${a} ${b}`)),
    random
  )

  return names.map((name, i) => {
    const id = name.toLowerCase().replace(" ", "-")
    // A realistic fleet is never uniform: a few customers are paused, a few are blocked.
    if (i % 53 === 17) return { id, name, status: "skipped", detail: "Customer is paused" }
    if (i % 167 === 40) return { id, name, status: "blocked", detail: "Workspace permission expired" }
    return { id, name, status: "pending", detail: `On ${FROM_VERSION}` }
  })
}

export interface WaveMember {
  index: number
  tFront: number
  tRun: number
  tDone: number
  outcome: Pick<FleetCell, "status" | "detail">
}

export interface WavePlan {
  label: string
  members: WaveMember[]
}

const OK: WaveMember["outcome"] = { status: "succeeded", detail: `On ${TO_VERSION}, refresh verified` }

/** Waves of 1, 5, 25 and the remainder, as in the FleetRollout manifest example. */
export function buildPlan(fleet: FleetCell[]): WavePlan[] {
  const random = mulberry32(1205)
  const targets = fleet.map((cell, index) => ({ cell, index })).filter((t) => t.cell.status === "pending")
  const order = shuffled(targets, random)
  const sizes = [1, 5, 25]
  const labels = ["Canary", "Early", "Wide", "Remaining"]

  const waves: WavePlan[] = []
  let cursor = 0
  for (let w = 0; w < 4; w++) {
    const slice = w < 3 ? order.slice(cursor, cursor + sizes[w]!) : order.slice(cursor).sort((a, b) => a.index - b.index)
    cursor += slice.length
    const spread = w < 3 ? 260 * Math.sqrt(slice.length) : 2600

    const members = slice.map((t, rank): WaveMember => {
      const tFront = (rank / Math.max(1, slice.length - 1)) * spread + random() * 140
      const tRun = tFront + 340
      const tDone = tRun + 520 + random() * 900
      let outcome = OK
      if (w === 2 && rank === 11) outcome = { status: "failed", detail: "Refresh failed: data source rejected the credentials" }
      if (w === 3 && rank % 71 === 30) outcome = { status: "failed", detail: "Import throttled: retry budget used up (429)" }
      if (w === 3 && rank === 208) outcome = { status: "action", detail: "Capacity assignment needs a Fabric admin" }
      return { index: t.index, tFront, tRun, tDone, outcome }
    })
    waves.push({ label: labels[w]!, members })
  }
  return waves
}

export interface CustomerRow {
  name: string
  slug: string
  tags: string[]
  release: string
  health: "healthy" | "warning" | "unhealthy" | "unknown"
  healthLabel?: string
  lastRefresh: string
  stale?: boolean
}

export const CUSTOMERS: CustomerRow[] = [
  { name: "Alder Logistics", slug: "alder-logistics", tags: ["production", "eu"], release: "1.2.0", health: "healthy", lastRefresh: "4 min ago" },
  { name: "Birch Dental", slug: "birch-dental", tags: ["production"], release: "1.2.0", health: "healthy", lastRefresh: "11 min ago" },
  { name: "Cinder Analytics", slug: "cinder-analytics", tags: ["production", "canary"], release: "1.2.0", health: "warning", healthLabel: "Refresh slow", lastRefresh: "52 min ago" },
  { name: "Dune Freight", slug: "dune-freight", tags: ["production", "us"], release: "1.1.0", health: "unhealthy", healthLabel: "Refresh failed", lastRefresh: "Yesterday, 23:10" },
  { name: "Ember Clinics", slug: "ember-clinics", tags: ["trial"], release: "1.1.0", health: "unknown", lastRefresh: "26 h ago", stale: true },
  { name: "Fjord Supply", slug: "fjord-supply", tags: ["production", "eu"], release: "1.2.0", health: "healthy", lastRefresh: "2 min ago" },
  { name: "Garnet Foods", slug: "garnet-foods", tags: ["production"], release: "1.0.3", health: "healthy", lastRefresh: "18 min ago" },
]
