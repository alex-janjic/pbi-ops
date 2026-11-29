import type { PlanRights, RightStatus } from "@pbi-ops/api-client"
import { type FleetStatus, StatusBadge } from "@pbi-ops/ui"
import { when } from "@/fleet/health"

/** How each answer is drawn. "Cannot tell" is never drawn as healthy: it is not an answer. */
const RIGHT: Record<RightStatus, { status: FleetStatus; label: string }> = {
  Ok: { status: "healthy", label: "In place" },
  Missing: { status: "failed", label: "Missing" },
  Unknown: { status: "unknown", label: "Cannot tell" },
}

function count(n: number, one: string, many: string) {
  return n === 1 ? `1 ${one}` : `${n.toLocaleString("en")} ${many}`
}

/**
 * What a rights check found: one line for each right the plan's remaining steps need, worst first.
 * It informs and never blocks. A plan can be applied whatever this says.
 */
export function RightsList({ rights }: { rights: PlanRights }) {
  const missing = rights.checks.filter((x) => x.status === "Missing").length
  const unknown = rights.checks.filter((x) => x.status === "Unknown").length

  return (
    <section aria-labelledby="rights" className="flex max-w-3xl flex-col gap-3">
      <div className="flex flex-col gap-1">
        <h2 id="rights" className="type-subtitle">
          Rights
        </h2>
        <p className="max-w-[66ch] type-ui text-ink-soft" aria-live="polite">
          {missing > 0
            ? `${count(missing, "right is", "rights are")} missing. The steps that need ${missing === 1 ? "it" : "them"} would fail.`
            : unknown > 0
              ? `Nothing is known to be missing. ${count(unknown, "right", "rights")} cannot be told from outside.`
              : "Everything this plan needs is in place."}{" "}
          Checked {when(rights.checkedAt)} for <span className="wrap-anywhere text-ink">{rights.checkedAs}</span>.
        </p>
      </div>

      <ul className="divide-y divide-line border-y border-line">
        {rights.checks.map((check) => (
          <li
            key={`${check.subject}|${check.what}|${check.status}`}
            className="flex flex-col items-start gap-2 py-3 sm:grid sm:grid-cols-[8.5rem_minmax(0,1fr)] sm:gap-4"
          >
            <StatusBadge size="sm" {...RIGHT[check.status]} />
            <div className="flex min-w-0 flex-col gap-0.5">
              <p className="type-ui text-ink">
                <span className="font-medium wrap-anywhere">{check.subject}</span>
                <span className="text-ink-soft">. {check.what}.</span>
              </p>
              <p className="max-w-[66ch] type-ui wrap-anywhere text-ink-soft">{check.detail}</p>
            </div>
          </li>
        ))}
      </ul>

      <p className="max-w-[66ch] type-caption text-ink-muted">
        "Cannot tell" means PBI-Ops cannot read it from outside. It does not mean the right is missing. A step that
        lacks a right fails with what Power BI answers, and the plan can be continued once the right is there.
      </p>
    </section>
  )
}
