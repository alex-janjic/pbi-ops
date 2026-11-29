import type { HealthStatus } from "@pbi-ops/api-client"
import {
  EmptyState,
  type FleetCell,
  FleetGrid,
  FleetLegend,
  type FleetStatus,
  Input,
  Skeleton,
  StatusBadge,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, redirect, useNavigate } from "@tanstack/react-router"
import { SearchXIcon, ServerOffIcon } from "lucide-react"
import * as React from "react"
import { FirstSteps } from "@/fleet/first-steps"
import { HEALTH, HEALTH_ORDER, reasonText } from "@/fleet/health"
import { CellText } from "@/fleet/screen"
import { customersQuery, estateQuery } from "@/lib/api"
import { FreshnessText } from "@/fleet/freshness"

const STATUSES = ["Healthy", "Warning", "Unhealthy", "Unknown"] as const satisfies readonly HealthStatus[]

export const Route = createFileRoute("/_app/")({
  head: () => ({ meta: [{ title: "Fleet · PBI-Ops" }] }),
  // The search and the filter live in the address, so a view of the fleet can be bookmarked or shared.
  validateSearch: (search: Record<string, unknown>): { q?: string; status?: HealthStatus[] } => {
    const status = (Array.isArray(search.status) ? search.status : search.status ? [search.status] : []).filter(
      (x): x is HealthStatus => STATUSES.includes(x as HealthStatus)
    )
    return {
      q: typeof search.q === "string" && search.q.trim() !== "" ? search.q : undefined,
      status: status.length > 0 ? status : undefined,
    }
  },
  // Until customers are confirmed there is no fleet to show: the System page says what is still to do.
  beforeLoad: async ({ context }) => {
    const estate = await context.queryClient.fetchQuery(estateQuery)
    if (!estate.namingRuleConfirmed) throw redirect({ to: "/system" })
  },
  component: Fleet,
})

function Fleet() {
  const { q, status } = Route.useSearch()
  const navigate = useNavigate({ from: "/" })
  const customers = useQuery(customersQuery)

  const all = customers.data ?? []
  const cells: FleetCell[] = React.useMemo(
    () => all.map((x) => ({ id: x.id, name: x.name, status: HEALTH[x.status].status, detail: reasonText(x) })),
    [all]
  )

  const needle = (q ?? "").trim().toLowerCase()
  const shown = all
    .filter((x) => (needle === "" || x.name.toLowerCase().includes(needle)) && (!status || status.includes(x.status)))
    // The ones that need someone come first.
    .sort((a, b) => HEALTH_ORDER.indexOf(a.status) - HEALTH_ORDER.indexOf(b.status) || a.name.localeCompare(b.name))

  const drawn = (status ?? []).map((x) => HEALTH[x].status)
  const toHealth = (next: FleetStatus[]) => STATUSES.filter((x) => next.includes(HEALTH[x].status))
  const attention = all.filter((x) => x.status !== "Healthy").length

  return (
    <div className="flex flex-col gap-8 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-col gap-1.5">
        <h1 className="type-title">Fleet</h1>
        <p className="max-w-[62ch] type-ui text-ink-soft" aria-live="polite">
          {customers.data && all.length === 0
            ? "No customers yet."
            : customers.data
            ? `${all.length.toLocaleString("en")} ${all.length === 1 ? "customer" : "customers"}. ${
                attention === 0 ? "None needs attention." : `${attention.toLocaleString("en")} ${attention === 1 ? "needs" : "need"} attention.`
              }`
            : "One cell per customer, drawn by health."}
        </p>
      </header>

      {customers.isPending ? (
        <Skeleton className="h-64 w-full max-w-5xl" />
      ) : customers.isError ? (
        <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read the fleet" className="max-w-3xl">
          The server did not answer. Reload the page to try again.
        </EmptyState>
      ) : all.length === 0 ? (
        // An empty grid and an empty table say nothing. What makes the first customer does.
        <FirstSteps />
      ) : (
        <>
          <section aria-label="Fleet grid" className="flex max-w-5xl flex-col gap-4">
            <FleetLegend
              cells={cells}
              statuses={HEALTH_ORDER.map((x) => HEALTH[x].status)}
              value={drawn}
              onChange={(next) => void navigate({ search: (prev) => ({ ...prev, status: toHealth(next).length ? toHealth(next) : undefined }) })}
            />
            <FleetGrid
              cells={cells}
              filter={drawn.length > 0 ? drawn : undefined}
              label={`Fleet, ${all.length} customers`}
              onSelect={(cell) => void navigate({ to: "/customers/$customerId", params: { customerId: cell.id } })}
            />
          </section>

          <section aria-labelledby="customers" className="flex max-w-5xl flex-col gap-3">
            <div className="flex flex-wrap items-end justify-between gap-3">
              <h2 id="customers" className="type-subtitle">
                Customers
              </h2>
              <Input
                type="search"
                aria-label="Search customers"
                placeholder="Search customers"
                defaultValue={q ?? ""}
                className="w-full sm:w-72"
                onChange={(event) =>
                  void navigate({ search: (prev) => ({ ...prev, q: event.target.value || undefined }), replace: true })
                }
              />
            </div>

            {shown.length === 0 ? (
              <EmptyState icon={SearchXIcon} title="No customer matches">
                Clear the search or the health filter to see the whole fleet.
              </EmptyState>
            ) : (
              <div className="overflow-x-auto rounded-md border border-line bg-surface">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Customer</TableHead>
                      <TableHead>Health</TableHead>
                      <TableHead className="text-right">Workspaces</TableHead>
                      <TableHead className="text-right">Reports</TableHead>
                      <TableHead className="text-right">Models</TableHead>
                      <TableHead>Data age</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {shown.map((customer) => (
                      <TableRow key={customer.id}>
                        <TableCell>
                          <div className="flex flex-col">
                            <Link
                              to="/customers/$customerId"
                              params={{ customerId: customer.id }}
                              className="font-medium text-ink underline-offset-4 hover:underline"
                            >
                              {customer.name}
                            </Link>
                            {customer.environments.length > 0 ? (
                              <span className="type-caption text-ink-muted">{customer.environments.join(", ")}</span>
                            ) : null}
                          </div>
                        </TableCell>
                        <TableCell>
                          <CellText className="flex max-w-[44ch] flex-col items-start gap-1">
                            <StatusBadge size="sm" {...HEALTH[customer.status]} />
                            {customer.reasons.map((reason) => (
                              <span key={reason.code} className="type-caption text-ink-muted">
                                {reason.text}
                              </span>
                            ))}
                          </CellText>
                        </TableCell>
                        <TableCell className="text-right type-data" data-numeric>{customer.workspaces.toLocaleString("en")}</TableCell>
                        <TableCell className="text-right type-data" data-numeric>{customer.reports.toLocaleString("en")}</TableCell>
                        <TableCell className="text-right type-data" data-numeric>{customer.semanticModels.toLocaleString("en")}</TableCell>
                        <TableCell className="whitespace-nowrap type-ui">
                          <FreshnessText freshness={customer.freshness} />
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </div>
            )}
            <p className="type-caption text-ink-muted">
              Showing {shown.length.toLocaleString("en")} of {all.length.toLocaleString("en")}.
            </p>
          </section>
        </>
      )}
    </div>
  )
}
