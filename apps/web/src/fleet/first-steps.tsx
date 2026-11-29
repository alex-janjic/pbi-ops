import { Button, Skeleton, StatusBadge } from "@pbi-ops/ui"
import { useQuery } from "@tanstack/react-query"
import { Link } from "@tanstack/react-router"
import type * as React from "react"
import { planOptionsQuery } from "@/lib/api"

function Step({
  title,
  done,
  children,
  action,
}: {
  title: string
  done: boolean
  children: React.ReactNode
  action: React.ReactNode
}) {
  return (
    <li className="flex flex-wrap items-start justify-between gap-x-8 gap-y-3 py-4">
      <div className="flex min-w-0 flex-1 basis-80 flex-col gap-1.5">
        <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
          <h3 className="type-ui font-semibold text-ink">{title}</h3>
          {done ? <StatusBadge size="sm" status="succeeded" label="Done" /> : <StatusBadge size="sm" status="pending" label="To do" />}
        </div>
        <p className="max-w-[58ch] type-ui text-ink-soft">{children}</p>
      </div>
      {action}
    </li>
  )
}

/**
 * Shown where the fleet would be while it has no customer: the way from an empty Power BI to a first
 * customer, in the order it has to be walked. Each step says whether it is done, from what is on record.
 */
export function FirstSteps() {
  const options = useQuery(planOptionsQuery)

  if (options.isPending) return <Skeleton className="h-56 w-full max-w-3xl" />
  // Without an answer the steps are still the steps; only what is done already cannot be said.
  const data = options.data
  const start = data?.prefixes[0] ?? ""
  const named = data?.namingRuleConfirmed ?? false
  const standard = data?.standardReports ?? 0
  const released = data?.releasedReports ?? 0
  const reportsReady = standard > 0 && released > 0

  return (
    <section aria-labelledby="first-steps" className="flex max-w-3xl flex-col gap-3">
      <div className="flex flex-col gap-1">
        <h2 id="first-steps" className="type-subtitle">
          Build your fleet from here
        </h2>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          No workspace in scope belongs to a customer yet. Three steps make the first one, and every customer after it
          is set up the same way.
        </p>
      </div>
      <ol className="divide-y divide-line border-y border-line">
        <Step
          title="1. Name your workspaces"
          done={named}
          action={
            <Button asChild variant="outline" size="sm">
              <Link to="/setup/customers">{named ? "Change the naming" : "Set the naming"}</Link>
            </Button>
          }
        >
          {named ? (
            <>
              A customer called Contoso gets the workspace <span className="type-data break-all text-ink">{start}Contoso</span>.
            </>
          ) : (
            "Say what a customer's workspace is called. Every new workspace is named by that rule."
          )}
        </Step>
        <Step
          title="2. Add your standard reports"
          done={reportsReady}
          action={
            <Button asChild variant={reportsReady ? "outline" : "default"} size="sm">
              <Link to="/catalog">Open the catalog</Link>
            </Button>
          }
        >
          {standard === 0
            ? "Upload the reports every customer should get, and mark them standard. A new customer is given each of them."
            : released === standard
              ? `${standard.toLocaleString("en")} standard ${standard === 1 ? "report is" : "reports are"} ready. A new customer is given ${standard === 1 ? "it" : "each of them"}.`
              : `${released.toLocaleString("en")} of ${standard.toLocaleString("en")} standard reports have a release. Only those are given to a new customer.`}
        </Step>
        <Step
          title="3. Onboard your first customer"
          done={false}
          action={
            <Button asChild variant={reportsReady ? "default" : "outline"} size="sm">
              <Link to="/changes/onboard">Onboard a customer</Link>
            </Button>
          }
        >
          PBI-Ops writes the plan first: the workspace, who can open it, and the standard reports. You read every
          step, and nothing is created until you apply it.
        </Step>
      </ol>
    </section>
  )
}
