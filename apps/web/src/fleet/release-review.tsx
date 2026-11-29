import type { CheckStatus, ReleaseChange, ReleaseCheck } from "@pbi-ops/api-client"
import { type FleetStatus, StatusBadge } from "@pbi-ops/ui"

/** How each finding of a check is drawn. A warning is something to read, not something that failed. */
const CHECK: Record<CheckStatus, { status: FleetStatus; label: string }> = {
  Ok: { status: "healthy", label: "Fits" },
  Warning: { status: "warning", label: "Read this" },
  Problem: { status: "failed", label: "Will not work" },
}

const ORDER: Record<CheckStatus, number> = { Problem: 0, Warning: 1, Ok: 2 }

function count(n: number, one: string, many: string) {
  return n === 1 ? `1 ${one}` : `${n.toLocaleString("en")} ${many}`
}

/** What the checks found, in a sentence. */
export function checksSummary(checks: ReleaseCheck[]) {
  const problems = checks.filter((x) => x.status === "Problem").length
  const warnings = checks.filter((x) => x.status === "Warning").length
  if (problems > 0) {
    return `${count(problems, "thing", "things")} will not work as ${problems === 1 ? "it is" : "they are"}${warnings > 0 ? `, and ${count(warnings, "more is", "more are")} worth reading` : ""}.`
  }
  if (warnings > 0) return `Nothing stands in the way. ${count(warnings, "thing is", "things are")} worth reading first.`
  return checks.length === 0 ? "There was nothing to check." : "Everything that was checked fits."
}

/**
 * What was looked at before a release goes out, worst first. It informs and never blocks: a release
 * can be rolled out whatever this says.
 */
export function ChecksList({ checks }: { checks: ReleaseCheck[] }) {
  if (checks.length === 0) return null
  return (
    <ul className="divide-y divide-line border-y border-line">
      {[...checks]
        .sort((a, b) => ORDER[a.status] - ORDER[b.status])
        .map((check) => (
          <li key={check.code} className="flex flex-col items-start gap-2 py-3 sm:grid sm:grid-cols-[8.5rem_minmax(0,1fr)] sm:gap-4">
            <StatusBadge size="sm" {...CHECK[check.status]} />
            <div className="flex min-w-0 flex-col gap-0.5">
              <p className="type-ui font-medium text-ink">{check.title}</p>
              <p className="max-w-[66ch] type-ui wrap-anywhere text-ink-soft">{check.text}</p>
            </div>
          </li>
        ))}
    </ul>
  )
}

const AREA: Record<string, string> = {
  parameter: "Parameters",
  "data source": "Data sources",
  dataset: "Datasets",
  subreport: "Subreports",
  page: "Pages",
  model: "Semantic model",
}

/** The differences between two releases, grouped by what kind of thing changed. */
export function ChangesList({ changes }: { changes: ReleaseChange[] }) {
  const areas = [...new Set(changes.map((x) => x.area))]
  return (
    <div className="flex flex-col gap-5">
      {areas.map((area) => (
        <div key={area} className="flex flex-col gap-1.5">
          <h3 className="type-ui font-semibold text-ink">{AREA[area] ?? area}</h3>
          <ul className="divide-y divide-line border-y border-line">
            {changes
              .filter((x) => x.area === area)
              .map((change) => (
                <li key={`${change.kind}:${change.name}`} className="flex flex-col gap-0.5 py-2.5">
                  <p className="max-w-[66ch] type-ui wrap-anywhere text-ink">{change.text}</p>
                  {change.needsFollowing ? (
                    <p className="type-caption font-medium text-attention-fg">Something outside the report has to change with it.</p>
                  ) : null}
                </li>
              ))}
          </ul>
        </div>
      ))}
    </div>
  )
}
