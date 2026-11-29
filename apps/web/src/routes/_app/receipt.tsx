import type { Receipt, RequestOutcome } from "@pbi-ops/api-client"
import {
  cn,
  EmptyState,
  type FleetStatus,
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
import { createFileRoute, Link } from "@tanstack/react-router"
import { ReceiptTextIcon, ServerOffIcon } from "lucide-react"
import { receiptQuery } from "@/lib/api"

const OUTCOMES = ["Sent", "Refused", "OverBudget", "Failed", "Replayed"] as const satisfies readonly RequestOutcome[]

export const Route = createFileRoute("/_app/receipt")({
  head: () => ({ meta: [{ title: "API receipt · PBI-Ops" }] }),
  // The filter lives in the address, so a filtered receipt can be shared or bookmarked.
  validateSearch: (search: Record<string, unknown>): { outcome?: RequestOutcome } => ({
    outcome: OUTCOMES.find((x) => x === search.outcome),
  }),
  component: ReceiptScreen,
})

const OUTCOME: Record<RequestOutcome, { status: FleetStatus; label: string; filter: string }> = {
  Sent: { status: "succeeded", label: "Sent", filter: "Sent" },
  Refused: { status: "blocked", label: "Refused", filter: "Refused" },
  OverBudget: { status: "paused", label: "Held back", filter: "Held back" },
  Failed: { status: "failed", label: "Failed", filter: "Failed" },
  Replayed: { status: "skipped", label: "Replayed", filter: "Replayed" },
}

/** The one question the receipt exists to answer: did anything but a read reach Microsoft? */
function Verdict({ summary }: { summary: Receipt["summary"] }) {
  const gets = summary.sent - summary.sentNotGet
  // Anything but a GET or the scanner changed something or made Power BI do something: an applied plan, an embed token, an export.
  const acted = summary.sentNotGetOtherThanScanner > 0

  return (
    <section aria-labelledby="verdict" className="flex max-w-3xl flex-col items-start gap-2">
      <h2 id="verdict" className="sr-only">
        Summary
      </h2>
      {acted ? (
        <StatusBadge status="pending" label="Reads and changes were sent" />
      ) : (
        <StatusBadge status="healthy" label="Only reads were sent" />
      )}
      <p className="max-w-[62ch] type-ui text-ink-soft">
        <span className="type-data text-ink" data-numeric>
          {summary.sent.toLocaleString("en")}
        </span>{" "}
        {summary.sent === 1 ? "request has" : "requests have"} reached Microsoft:{" "}
        <span data-numeric>{gets.toLocaleString("en")}</span> GET
        {summary.sentNotGet > 0 ? (
          <>
            {" "}
            and <span data-numeric>{(summary.sentNotGet - summary.sentNotGetOtherThanScanner).toLocaleString("en")}</span> to the
            metadata scanner, the one request that is not a GET and changes nothing
          </>
        ) : null}
        .
        {acted ? (
          <>
            {" "}
            <span data-numeric>{summary.sentNotGetOtherThanScanner.toLocaleString("en")}</span> other{" "}
            {summary.sentNotGetOtherThanScanner === 1 ? "request" : "requests"} changed something or asked Power BI to do
            something: steps of plans that were applied, embed tokens and exports. Filter by Sent to see each one.
          </>
        ) : null}
        {summary.refused > 0 ? (
          <>
            {" "}
            <span data-numeric>{summary.refused.toLocaleString("en")}</span>{" "}
            {summary.refused === 1 ? "request was" : "requests were"} refused before sending.
          </>
        ) : null}
      </p>
    </section>
  )
}

function ReceiptScreen() {
  const { outcome } = Route.useSearch()
  const receipt = useQuery(receiptQuery(outcome))

  const filters: { label: string; outcome?: RequestOutcome; count?: number }[] = receipt.data
    ? [
        { label: "All" },
        { label: OUTCOME.Sent.filter, outcome: "Sent", count: receipt.data.summary.sent },
        { label: OUTCOME.Refused.filter, outcome: "Refused", count: receipt.data.summary.refused },
        { label: OUTCOME.OverBudget.filter, outcome: "OverBudget", count: receipt.data.summary.overBudget },
        { label: OUTCOME.Failed.filter, outcome: "Failed", count: receipt.data.summary.failed },
        ...(receipt.data.summary.replayed > 0
          ? [{ label: OUTCOME.Replayed.filter, outcome: "Replayed" as const, count: receipt.data.summary.replayed }]
          : []),
      ]
    : []

  const total = receipt.data
    ? receipt.data.summary.sent + receipt.data.summary.refused + receipt.data.summary.overBudget + receipt.data.summary.failed + receipt.data.summary.replayed
    : 0

  return (
    <div className="flex flex-col gap-8 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-col gap-1.5">
        <h1 className="type-title">API receipt</h1>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          Every request PBI-Ops has made, or refused to make, to Microsoft. Only the route is kept: no query string, no
          body, no token.
        </p>
      </header>

      {receipt.isPending ? (
        <Skeleton className="h-40 w-full max-w-5xl" />
      ) : receipt.isError ? (
        <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read the receipt" className="max-w-3xl">
          The server did not answer. Reload the page to try again.
        </EmptyState>
      ) : total === 0 ? (
        <EmptyState icon={ReceiptTextIcon} title="Nothing has been sent to Microsoft" className="max-w-3xl">
          Requests appear here once a real Power BI connection is used. The demo fleet is simulated and sends nothing.
        </EmptyState>
      ) : (
        <>
          <Verdict summary={receipt.data.summary} />

          <section aria-labelledby="requests" className="flex max-w-5xl flex-col gap-3">
            <h2 id="requests" className="type-subtitle">
              Requests
            </h2>

            <nav aria-label="Filter by outcome">
              <ul className="flex w-fit flex-wrap border border-line-strong p-0.5">
                {filters.map((filter) => {
                  const on = filter.outcome === outcome
                  return (
                    <li key={filter.label}>
                      <Link
                        to="/receipt"
                        search={filter.outcome ? { outcome: filter.outcome } : {}}
                        aria-current={on ? "true" : undefined}
                        className={cn(
                          "flex h-8 items-center gap-2 px-3 type-ui transition-colors duration-(--dur-fast) ease-out",
                          on ? "bg-ink font-medium text-ink-inverse" : "text-ink-soft hover:bg-mist hover:text-ink"
                        )}
                      >
                        {filter.label}
                        {filter.count === undefined ? null : (
                          <span className={cn("type-data", on ? "text-ink-inverse" : "text-ink-muted")} data-numeric>
                            {filter.count.toLocaleString("en")}
                          </span>
                        )}
                      </Link>
                    </li>
                  )
                })}
              </ul>
            </nav>

            {receipt.data.items.length === 0 ? (
              <EmptyState icon={ReceiptTextIcon} title="No requests with this outcome">
                Choose another filter to see the rest of the receipt.
              </EmptyState>
            ) : (
              <div className="overflow-x-auto rounded-md border border-line bg-surface">
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Time</TableHead>
                      <TableHead>Method</TableHead>
                      <TableHead>Route</TableHead>
                      <TableHead>Outcome</TableHead>
                      <TableHead className="text-right">Status</TableHead>
                      <TableHead className="text-right">Took</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {receipt.data.items.map((item) => (
                      <TableRow key={item.id}>
                        <TableCell className="whitespace-nowrap type-data">
                          <time dateTime={item.at}>
                            {new Date(item.at).toLocaleString("en", { dateStyle: "medium", timeStyle: "medium" })}
                          </time>
                        </TableCell>
                        <TableCell className={cn("type-data", item.method !== "GET" && "font-semibold text-ink")}>{item.method}</TableCell>
                        <TableCell>
                          <div className="flex flex-col gap-0.5">
                            <span className="type-data text-ink">{item.route}</span>
                            <span className="type-caption text-ink-muted">{item.host}</span>
                            {item.reason ? <span className="max-w-[60ch] type-caption text-ink-soft">{item.reason}</span> : null}
                          </div>
                        </TableCell>
                        <TableCell>
                          <StatusBadge size="sm" status={OUTCOME[item.outcome].status} label={OUTCOME[item.outcome].label} />
                        </TableCell>
                        <TableCell className="text-right type-data" data-numeric>{item.status ?? ""}</TableCell>
                        <TableCell className="text-right whitespace-nowrap type-data" data-numeric>
                          {item.durationMs.toLocaleString("en")} ms
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </div>
            )}
            <p className="type-caption text-ink-muted">Showing the newest {receipt.data.items.length.toLocaleString("en")}.</p>
          </section>
        </>
      )}
    </div>
  )
}
