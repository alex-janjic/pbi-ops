import { Button, EmptyState, Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@pbi-ops/ui"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import { ChartNoAxesColumnIcon } from "lucide-react"
import * as React from "react"
import { KIND } from "@/fleet/catalog"
import { CustomerLink, Figures, Screen, Sheet } from "@/fleet/screen"
import { count, DayStrip, day, opened, ReadingNote } from "@/fleet/usage"
import { usageQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/usage")({
  head: () => ({ meta: [{ title: "Usage · PBI-Ops" }] }),
  component: Usage,
})

/** Rows shown before "Show all": enough to see the least used, not so many that the next section is lost. */
const FIRST = 12

function ShowAll({ total, all, onShow }: { total: number; all: boolean; onShow: () => void }) {
  if (all || total <= FIRST) return null
  return (
    <Button variant="outline" size="sm" className="self-start" onClick={onShow}>
      Show all {total.toLocaleString("en")}
    </Button>
  )
}

function Usage() {
  const view = useQuery(usageQuery)
  const { operator } = Route.useRouteContext()
  const [allItems, setAllItems] = React.useState(false)
  const [allCustomers, setAllCustomers] = React.useState(false)
  const data = view.data

  return (
    <Screen
      title="Usage"
      lead="How often reports were opened in the last four weeks: in Power BI, from its activity log, and in the host product, from the embed tokens and exports PBI-Ops hands out. Only counts are kept; who opened a report is never stored."
      state={view.isPending ? "loading" : view.isError ? "error" : "ready"}
    >
      {data && data.customers.length === 0 ? (
        <EmptyState icon={ChartNoAxesColumnIcon} title="No customers yet" className="max-w-3xl">
          Usage is shown per customer and per standard report. It shows here once customers are confirmed.
        </EmptyState>
      ) : data ? (
        <>
          <ReadingNote reading={data.reading} owner={operator.role === "Owner"} />

          <Figures
            figures={[
              { label: "Opened in Power BI", value: data.totals.views },
              { label: "Opened in the host product", value: data.totals.embeds },
              { label: "Exported", value: data.totals.exports },
            ]}
          />

          <DayStrip days={data.days} label="Times opened, each day of the last four weeks" />

          <section aria-labelledby="items" className="flex flex-col gap-3">
            <div className="flex max-w-6xl flex-col gap-1">
              <h2 id="items" className="type-subtitle">
                Standard reports, least used first
              </h2>
              <p className="max-w-[62ch] type-ui text-ink-soft">
                A report nobody opens is still released, checked and kept in step for every customer. These are the ones
                to ask about.
              </p>
            </div>
            {data.items.length === 0 ? (
              <EmptyState icon={ChartNoAxesColumnIcon} title="No standard reports" className="max-w-3xl">
                The catalog has no standard reports yet, so there is nothing to compare.
              </EmptyState>
            ) : (
              <>
                <Sheet>
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>Report</TableHead>
                        <TableHead className="hidden sm:table-cell">Kind</TableHead>
                        <TableHead className="text-right">Opened by</TableHead>
                        <TableHead className="text-right">Times opened</TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {(allItems ? data.items : data.items.slice(0, FIRST)).map((item) => (
                        <TableRow key={`${item.kind}:${item.name}`}>
                          <TableCell>
                            <Link
                              to="/catalog/item"
                              search={{ name: item.name, kind: item.kind }}
                              className="font-medium text-ink underline-offset-4 hover:underline"
                            >
                              {item.name}
                            </Link>
                          </TableCell>
                          <TableCell className="hidden whitespace-nowrap sm:table-cell">{KIND[item.kind].one}</TableCell>
                          <TableCell className="whitespace-nowrap text-right type-data" data-numeric>
                            <span className={item.openedBy === 0 && data.reading.complete ? "text-attention-fg" : undefined}>
                              {item.openedBy.toLocaleString("en")}
                            </span>
                            <span className="text-ink-muted"> of {count(item.customers, "customer", "customers")}</span>
                          </TableCell>
                          <TableCell className="text-right type-data" data-numeric>
                            {opened(item.counts).toLocaleString("en")}
                          </TableCell>
                        </TableRow>
                      ))}
                    </TableBody>
                  </Table>
                </Sheet>
                <ShowAll total={data.items.length} all={allItems} onShow={() => setAllItems(true)} />
              </>
            )}
          </section>

          <section aria-labelledby="customers" className="flex flex-col gap-3">
            <div className="flex max-w-6xl flex-col gap-1">
              <h2 id="customers" className="type-subtitle">
                Customers, least active first
              </h2>
              <p className="max-w-[62ch] type-ui text-ink-soft">
                A customer that stopped opening its reports may have stopped using them, or may be about to leave.
              </p>
            </div>
            <Sheet>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>Customer</TableHead>
                    <TableHead className="text-right">Times opened</TableHead>
                    <TableHead className="text-right">Days with use</TableHead>
                    <TableHead className="text-right">Reports opened</TableHead>
                    <TableHead>Last opened</TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {(allCustomers ? data.customers : data.customers.slice(0, FIRST)).map((customer) => (
                    <TableRow key={customer.customerId}>
                      <TableCell className="font-medium">
                        <CustomerLink customer={{ id: customer.customerId, name: customer.name }} />
                      </TableCell>
                      <TableCell className="text-right type-data" data-numeric>
                        {opened(customer.counts).toLocaleString("en")}
                      </TableCell>
                      <TableCell className="text-right type-data" data-numeric>
                        {customer.daysOpened.toLocaleString("en")}
                      </TableCell>
                      <TableCell className="whitespace-nowrap text-right type-data" data-numeric>
                        {customer.reportsOpened.toLocaleString("en")}
                        <span className="text-ink-muted"> of {customer.reports.toLocaleString("en")}</span>
                      </TableCell>
                      <TableCell className="whitespace-nowrap">
                        {customer.lastOpened ? (
                          day(customer.lastOpened)
                        ) : (
                          <span className={data.reading.complete && customer.reports > 0 ? "text-attention-fg" : "text-ink-muted"}>
                            Not in four weeks
                          </span>
                        )}
                      </TableCell>
                    </TableRow>
                  ))}
                </TableBody>
              </Table>
            </Sheet>
            <ShowAll total={data.customers.length} all={allCustomers} onShow={() => setAllCustomers(true)} />
          </section>
        </>
      ) : null}
    </Screen>
  )
}
