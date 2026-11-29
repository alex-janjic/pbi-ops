import { Button, EmptyState, StatusBadge, Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@pbi-ops/ui"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import { ClipboardListIcon } from "lucide-react"
import { LimitNotice, LockNotice, PLAN_KIND, PLAN_STATUS } from "@/fleet/changes"
import { EnvironmentsSection } from "@/fleet/environments"
import { when } from "@/fleet/health"
import { Screen, Sheet } from "@/fleet/screen"
import { plansQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/changes/")({
  head: () => ({ meta: [{ title: "Changes · PBI-Ops" }] }),
  component: ChangesScreen,
})

function ChangesScreen() {
  const view = useQuery(plansQuery)
  const data = view.data

  return (
    <Screen
      title="Changes"
      lead="Every change to Power BI is written down as a plan first. A plan lists each step in order, and applying it does exactly those steps and nothing else."
      state={view.isPending ? "loading" : view.isError ? "error" : "ready"}
    >
      {data ? (
        <>
          {data.locked ? <LockNotice reason={data.lockReason} /> : data.real ? <LimitNotice limit={data.limit} /> : null}

          <section aria-labelledby="start" className="flex max-w-6xl flex-col gap-3">
            <h2 id="start" className="type-subtitle">
              Write a plan
            </h2>
            <div className="flex flex-wrap items-center gap-x-6 gap-y-3">
              <Button asChild>
                <Link to="/changes/onboard">Onboard a customer</Link>
              </Button>
              <p className="max-w-[58ch] type-ui text-ink-soft">
                To roll out a report, open it in the{" "}
                <Link to="/catalog" className="text-blue underline underline-offset-4 hover:text-blue-deep">
                  Catalog
                </Link>{" "}
                and start from one of its releases. To remove a customer, open its page from the{" "}
                <Link to="/" className="text-blue underline underline-offset-4 hover:text-blue-deep">
                  Fleet
                </Link>{" "}
                and plan its offboarding there.
              </p>
            </div>
          </section>

          <EnvironmentsSection />

          <section aria-labelledby="plans" className="flex max-w-6xl flex-col gap-3">
            <h2 id="plans" className="type-subtitle">
              Plans
            </h2>
            {data.plans.length === 0 ? (
              <EmptyState icon={ClipboardListIcon} title="No plans yet" className="max-w-3xl">
                A plan you write is kept here: as a draft until it is applied, and afterwards as the record of what was
                done, by whom and how each step went.
              </EmptyState>
            ) : (
              <Sheet>
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Plan</TableHead>
                      <TableHead>State</TableHead>
                      <TableHead className="text-right">Steps done</TableHead>
                      <TableHead>Written</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {data.plans.map((plan) => (
                      <TableRow key={plan.id}>
                        <TableCell>
                          <div className="flex flex-col">
                            <Link
                              to="/changes/$planId"
                              params={{ planId: plan.id }}
                              className="font-medium text-blue underline underline-offset-4 hover:text-blue-deep"
                            >
                              {plan.title}
                            </Link>
                            <span className="type-caption text-ink-muted">{PLAN_KIND[plan.kind]}</span>
                          </div>
                        </TableCell>
                        <TableCell>
                          <StatusBadge size="sm" {...PLAN_STATUS[plan.status]} />
                        </TableCell>
                        <TableCell className="text-right type-data" data-numeric>
                          {plan.done.toLocaleString("en")} of {plan.steps.toLocaleString("en")}
                          {plan.failed > 0 ? <span className="text-critical-fg"> · {plan.failed.toLocaleString("en")} failed</span> : null}
                        </TableCell>
                        <TableCell>
                          <div className="flex flex-col">
                            <span>{when(plan.createdAt)}</span>
                            <span className="type-caption text-ink-muted">{plan.createdBy}</span>
                          </div>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </Sheet>
            )}
          </section>
        </>
      ) : null}
    </Screen>
  )
}
