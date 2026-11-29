import {
  cn,
  EmptyState,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
  StatusBadge,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router"
import { ScrollTextIcon } from "lucide-react"
import { when } from "@/fleet/health"
import { CellText, Screen, Sheet } from "@/fleet/screen"
import { auditQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/audit")({
  head: () => ({ meta: [{ title: "Audit · PBI-Ops" }] }),
  validateSearch: (search: Record<string, unknown>): { who?: string; failed?: boolean } => ({
    who: typeof search.who === "string" && search.who !== "" ? search.who : undefined,
    failed: search.failed === true || search.failed === "true" ? true : undefined,
  }),
  component: AuditScreen,
})

const EVERYONE = "everyone"

/** What an answer means to a person, for the statuses the server gives most. */
function outcome(status: number) {
  if (status < 400) return "Done"
  if (status === 401) return "Not signed in"
  if (status === 403) return "Not allowed"
  if (status === 423) return "Locked"
  if (status === 429) return "Too many attempts"
  return "Refused"
}

function AuditScreen() {
  const { who, failed } = Route.useSearch()
  const navigate = useNavigate({ from: "/audit" })
  const view = useQuery(auditQuery(who, failed))
  const data = view.data

  return (
    <Screen
      title="Audit"
      lead="Who asked PBI-Ops to do what, and how it was answered. Everything that is not a read is recorded, including what was refused. No request body is kept, so no password, secret or file is in here."
      state={view.isPending ? "loading" : view.isError ? "error" : "ready"}
    >
      {data ? (
        <section aria-labelledby="log" className="flex max-w-6xl flex-col gap-3">
          <div className="flex flex-wrap items-end justify-between gap-3">
            <nav aria-label="Filter the audit log">
              <ul className="flex w-fit flex-wrap border border-line-strong p-0.5">
                {[
                  { label: "Everything", on: !failed, search: { failed: undefined } },
                  { label: "Refused only", on: failed === true, search: { failed: true } },
                ].map((filter) => (
                  <li key={filter.label}>
                    <Link
                      to="/audit"
                      search={(previous) => ({ ...previous, ...filter.search })}
                      aria-current={filter.on ? "true" : undefined}
                      className={cn(
                        "flex h-8 items-center px-3 type-ui transition-colors duration-(--dur-fast) ease-out",
                        filter.on ? "bg-ink font-medium text-ink-inverse" : "text-ink-soft hover:bg-mist hover:text-ink"
                      )}
                    >
                      {filter.label}
                    </Link>
                  </li>
                ))}
              </ul>
            </nav>
            <Select
              value={who ?? EVERYONE}
              onValueChange={(value) => void navigate({ search: (previous) => ({ ...previous, who: value === EVERYONE ? undefined : value }) })}
            >
              <SelectTrigger aria-label="Filter by who asked" className="w-full sm:w-72">
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value={EVERYONE}>Everyone</SelectItem>
                {data.actors.map((actor) => (
                  <SelectItem key={actor} value={actor}>
                    {actor}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          </div>

          {data.events.length === 0 ? (
            <EmptyState icon={ScrollTextIcon} title={who || failed ? "Nothing matches" : "Nothing has been recorded yet"} className="max-w-3xl">
              {who || failed
                ? "No recorded request fits the filter as it is set."
                : "A line appears here for every request that changes something or tries to."}
            </EmptyState>
          ) : (
            <>
              <h2 id="log" className="sr-only">
                Recorded requests
              </h2>
              <Sheet>
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>When</TableHead>
                      <TableHead>Who</TableHead>
                      <TableHead>What was asked</TableHead>
                      <TableHead>Answer</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {data.events.map((event) => (
                      <TableRow key={event.id}>
                        <TableCell className="whitespace-nowrap type-ui text-ink-soft">{when(event.at)}</TableCell>
                        <TableCell>
                          <CellText className="max-w-[30ch] min-w-[14ch] break-all text-ink">{event.actor}</CellText>
                        </TableCell>
                        <TableCell>
                          <CellText className="flex max-w-[58ch] flex-col">
                            <span className="type-ui text-ink">{event.summary || event.action}</span>
                            <span className="type-caption break-all text-ink-muted">
                              {event.method} {event.path}
                            </span>
                          </CellText>
                        </TableCell>
                        <TableCell>
                          <div className="flex flex-col items-start gap-1">
                            <StatusBadge size="sm" status={event.succeeded ? "succeeded" : "failed"} label={outcome(event.status)} />
                            <span className="type-caption text-ink-muted" data-numeric>
                              {event.status}
                            </span>
                          </div>
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </Sheet>
              <p className="type-caption text-ink-muted" data-numeric>
                Showing the newest {data.events.length.toLocaleString("en")} of {data.total.toLocaleString("en")}.
              </p>
            </>
          )}
        </section>
      ) : null}
    </Screen>
  )
}
