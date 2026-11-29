import type { Finding, FindingSeverity } from "@pbi-ops/api-client"
import {
  Badge,
  Button,
  cn,
  EmptyState,
  type FleetStatus,
  Input,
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
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router"
import { ExternalLinkIcon, ListChecksIcon, SearchXIcon } from "lucide-react"
import * as React from "react"
import { PlanButton } from "@/fleet/changes"
import { when } from "@/fleet/health"
import { CellText, CustomerLink, Figures, Screen, Sheet } from "@/fleet/screen"
import { dismissFinding, findingsQuery } from "@/lib/api"

const SHOWS = ["critical", "warning", "info", "dismissed"] as const
type Show = (typeof SHOWS)[number]

/** Rows drawn before the operator asks for the rest. A long list is narrowed, not scrolled. */
const PAGE = 200

export const Route = createFileRoute("/_app/findings")({
  head: () => ({ meta: [{ title: "Findings · PBI-Ops" }] }),
  validateSearch: (search: Record<string, unknown>): { show?: Show; rule?: string; q?: string } => ({
    show: SHOWS.find((x) => x === search.show),
    rule: typeof search.rule === "string" && search.rule !== "" ? search.rule : undefined,
    q: typeof search.q === "string" && search.q.trim() !== "" ? search.q : undefined,
  }),
  component: FindingsScreen,
})

/** Critical and Warning use the states a customer's health is drawn with. Info is plain: it never changes health. */
const SEVERITY: Record<FindingSeverity, FleetStatus | null> = { Critical: "unhealthy", Warning: "warning", Info: null }

const ABOUT: Record<string, string> = {
  customer: "Customer",
  workspace: "Workspace",
  model: "Semantic model",
  connection: "Connection",
  "data-source": "Data source",
  gateway: "Gateway, by its ID",
  "expected-customer": "Expected customer",
  "catalog-item": "Standard report",
  subscription: "Subscription in Power BI",
  fleet: "Whole fleet",
}

function DismissButton({ finding }: { finding: Finding }) {
  const dismissed = finding.dismissedAt != null
  const change = useMutation({ mutationFn: () => dismissFinding(finding.key, !dismissed) })

  return (
    <Button
      variant="outline"
      size="xs"
      disabled={change.isPending}
      aria-label={`${dismissed ? "Bring back" : "Dismiss"}: ${finding.title}, ${finding.subjectName}`}
      onClick={() => change.mutate()}
    >
      {dismissed ? "Bring back" : "Dismiss"}
    </Button>
  )
}

function FindingsScreen() {
  const { show, rule, q } = Route.useSearch()
  const navigate = useNavigate({ from: "/findings" })
  const view = useQuery(findingsQuery)
  const [all, setAll] = React.useState(false)

  const needle = (q ?? "").trim().toLowerCase()
  const matching = (view.data?.findings ?? []).filter(
    (x) =>
      (show === "dismissed" ? x.dismissedAt != null : x.dismissedAt == null && (!show || x.severity.toLowerCase() === show)) &&
      (!rule || x.rule === rule) &&
      (needle === "" || [x.title, x.subjectName, x.customer?.name ?? "", x.text].some((text) => text.toLowerCase().includes(needle)))
  )
  const shown = all ? matching : matching.slice(0, PAGE)
  const data = view.data
  const open = data ? data.critical + data.warning + data.info : 0

  const filters: { show?: Show; label: string; count: number }[] = data
    ? [
        { label: "Open", count: open },
        { show: "critical", label: "Critical", count: data.critical },
        { show: "warning", label: "Warning", count: data.warning },
        { show: "info", label: "Worth knowing", count: data.info },
        { show: "dismissed", label: "Dismissed", count: data.dismissed },
      ]
    : []

  return (
    <Screen
      title="Findings"
      lead="Everything that needs attention across the fleet, worked out from the last import. A customer's health on the Fleet screen is the roll-up of its findings here, and of nothing else."
      state={view.isPending ? "loading" : view.isError ? "error" : "ready"}
    >
      {data && data.findings.length === 0 ? (
        <EmptyState icon={ListChecksIcon} title="No findings" className="max-w-3xl">
          Findings are worked out from what was imported: refresh state, the catalog, connections and access. Nothing
          imported so far raises one.
        </EmptyState>
      ) : data ? (
        <>
          <Figures
            figures={[
              { label: "Critical", value: data.critical, tone: "critical" },
              { label: "Warning", value: data.warning, tone: "attention" },
              { label: "Worth knowing", value: data.info },
              { label: "Dismissed", value: data.dismissed },
            ]}
          />

          <section aria-labelledby="list" className="flex max-w-6xl flex-col gap-3">
            <div className="flex flex-col gap-1">
              <h2 id="list" className="type-subtitle">
                What was found
              </h2>
              <p className="max-w-[66ch] type-ui text-ink-soft">
                Dismiss a finding you have dealt with or accept. It stops counting toward the customer's health. If the
                problem goes away and later returns, it is shown again.
              </p>
            </div>

            {show !== "dismissed" ? (
              <PlanButton
                request={{ kind: "Repair", customerId: null, repair: { rules: rule ? [rule] : [] } }}
                hint={
                  rule
                    ? "Writes a plan that acts on the open findings of this kind. You read it before anything happens."
                    : "Writes a plan for every open finding that a change can fix: failed refreshes, schedules, missing reports, access and connections."
                }
              >
                Plan a repair
              </PlanButton>
            ) : null}

            <div className="flex flex-wrap items-end justify-between gap-3">
              <nav aria-label="Filter findings">
                <ul className="flex w-fit flex-wrap border border-line-strong p-0.5">
                  {filters.map((filter) => {
                    const on = filter.show === show
                    return (
                      <li key={filter.label}>
                        <Link
                          to="/findings"
                          search={(previous) => ({ ...previous, show: filter.show })}
                          aria-current={on ? "true" : undefined}
                          className={cn(
                            "flex h-8 items-center gap-2 px-3 type-ui transition-colors duration-(--dur-fast) ease-out",
                            on ? "bg-ink font-medium text-ink-inverse" : "text-ink-soft hover:bg-mist hover:text-ink"
                          )}
                        >
                          {filter.label}
                          <span className={cn("type-data", on ? "text-ink-inverse" : "text-ink-muted")} data-numeric>
                            {filter.count.toLocaleString("en")}
                          </span>
                        </Link>
                      </li>
                    )
                  })}
                </ul>
              </nav>

              <div className="flex w-full flex-wrap gap-3 sm:w-auto">
                <Select
                  value={rule ?? "all"}
                  onValueChange={(value) => void navigate({ search: (previous) => ({ ...previous, rule: value === "all" ? undefined : value }) })}
                >
                  <SelectTrigger aria-label="Filter by kind of finding" className="w-full sm:w-64">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="all">Every kind of finding</SelectItem>
                    {data.rules.map((x) => (
                      <SelectItem key={x.rule} value={x.rule}>
                        {x.title}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
                <Input
                  type="search"
                  aria-label="Search findings"
                  placeholder="Search by customer, item or reason"
                  defaultValue={q ?? ""}
                  className="w-full sm:w-72"
                  onChange={(event) =>
                    void navigate({ search: (previous) => ({ ...previous, q: event.target.value || undefined }), replace: true })
                  }
                />
              </div>
            </div>

            {matching.length === 0 ? (
              <EmptyState
                icon={SearchXIcon}
                title={show === "dismissed" && !rule && needle === "" ? "Nothing has been dismissed" : "No finding matches"}
                className="max-w-3xl"
                action={
                  show || rule || needle !== "" ? (
                    <Link to="/findings" className="type-ui text-blue underline underline-offset-4 hover:text-blue-deep">
                      Show every open finding
                    </Link>
                  ) : undefined
                }
              >
                {show === "dismissed" && !rule && needle === ""
                  ? "Findings you dismiss are kept here, so you can bring one back."
                  : "Nothing fits the filters and the search as they are set."}
              </EmptyState>
            ) : (
              <>
                <Sheet>
                  <Table>
                    <TableHeader>
                      <TableRow>
                        <TableHead>Finding</TableHead>
                        <TableHead>About</TableHead>
                        <TableHead>Why</TableHead>
                        <TableHead>
                          <span className="sr-only">Actions</span>
                        </TableHead>
                      </TableRow>
                    </TableHeader>
                    <TableBody>
                      {shown.map((finding) => {
                        const status = SEVERITY[finding.severity]
                        return (
                          <TableRow key={finding.key}>
                            <TableCell>
                              <div className="flex flex-col items-start gap-1">
                                {status ? (
                                  <StatusBadge size="sm" status={status} label={finding.title} />
                                ) : (
                                  <Badge variant="outline">{finding.title}</Badge>
                                )}
                                {finding.dismissedAt ? (
                                  <span className="type-caption text-ink-muted">Dismissed {when(finding.dismissedAt)}</span>
                                ) : null}
                              </div>
                            </TableCell>
                            <TableCell>
                              <div className="flex flex-col">
                                {finding.subjectType === "customer" && finding.customer ? (
                                  <span className="font-medium">
                                    <CustomerLink customer={finding.customer} />
                                  </span>
                                ) : (
                                  <span className="font-medium text-ink">{finding.subjectName}</span>
                                )}
                                <span className="type-caption text-ink-muted">
                                  {ABOUT[finding.subjectType] ?? finding.subjectType}
                                  {finding.subjectType !== "customer" && finding.customer ? (
                                    <>
                                      {" of "}
                                      <CustomerLink customer={finding.customer} />
                                    </>
                                  ) : null}
                                </span>
                              </div>
                            </TableCell>
                            <TableCell>
                              <CellText className="type-ui text-ink-soft">{finding.text}</CellText>
                            </TableCell>
                            <TableCell>
                              <div className="flex items-center justify-end gap-4">
                                {finding.portalUrl ? (
                                  <a
                                    href={finding.portalUrl}
                                    target="_blank"
                                    rel="noreferrer"
                                    aria-label={`Open ${finding.subjectName} in Power BI (new tab)`}
                                    className="inline-flex items-center gap-1 whitespace-nowrap text-blue underline underline-offset-4 hover:text-blue-deep"
                                  >
                                    Open
                                    <ExternalLinkIcon aria-hidden className="size-3.5" />
                                  </a>
                                ) : null}
                                {finding.rule === "expected-missing" && finding.dismissedAt == null ? (
                                  <Link
                                    to="/changes/onboard"
                                    search={{ name: finding.subjectName }}
                                    className="whitespace-nowrap text-blue underline underline-offset-4 hover:text-blue-deep"
                                  >
                                    Plan onboarding
                                  </Link>
                                ) : null}
                                <DismissButton finding={finding} />
                              </div>
                            </TableCell>
                          </TableRow>
                        )
                      })}
                    </TableBody>
                  </Table>
                </Sheet>
                {matching.length > shown.length ? (
                  <div className="flex flex-wrap items-center gap-3 type-ui text-ink-soft">
                    <span data-numeric>
                      Showing {shown.length.toLocaleString("en")} of {matching.length.toLocaleString("en")}. Narrow it with the
                      filters or the search.
                    </span>
                    <Button variant="link" onClick={() => setAll(true)}>
                      Show all
                    </Button>
                  </div>
                ) : null}
              </>
            )}
          </section>
        </>
      ) : null}
    </Screen>
  )
}
