import type { CustomerDetail, CustomerUsage } from "@pbi-ops/api-client"
import {
  Badge,
  EmptyState,
  type FleetStatus,
  Skeleton,
  StatusBadge,
  Switch,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import { ArrowLeftIcon, ExternalLinkIcon, SearchXIcon, ServerOffIcon } from "lucide-react"
import type * as React from "react"
import { KIND } from "@/fleet/catalog"
import { PlanButton } from "@/fleet/changes"
import { HEALTH, reasonText, when } from "@/fleet/health"
import { PointsAt } from "@/fleet/screen"
import { asOf, type Freshness, FreshnessText } from "@/fleet/freshness"
import { DayStrip, day, opened, ReadingNote } from "@/fleet/usage"
import { customerQuery, customerUsageQuery, givePack } from "@/lib/api"

export const Route = createFileRoute("/_app/customers/$customerId")({
  head: () => ({ meta: [{ title: "Customer · PBI-Ops" }] }),
  component: CustomerPage,
})

/** Every item links to its page in Power BI. It opens in a new tab, and says so. */
function Portal({ href, label }: { href: string; label: string }) {
  return (
    <a
      href={href}
      target="_blank"
      rel="noreferrer"
      aria-label={`Open ${label} in Power BI (new tab)`}
      className="inline-flex items-center gap-1 whitespace-nowrap text-blue underline underline-offset-4 hover:text-blue-deep"
    >
      Open
      <ExternalLinkIcon aria-hidden className="size-3.5" />
    </a>
  )
}

function Section({ id, title, count, children }: { id: string; title: string; count: number; children: React.ReactNode }) {
  return (
    <section aria-labelledby={id} className="flex max-w-5xl flex-col gap-3">
      <h2 id={id} className="flex items-baseline gap-2 type-subtitle">
        {title}
        <span className="type-data text-ink-muted" data-numeric>
          {count.toLocaleString("en")}
        </span>
      </h2>
      {children}
    </section>
  )
}

function Sheet({ children }: { children: React.ReactNode }) {
  return <div className="overflow-x-auto rounded-md border border-line bg-surface">{children}</div>
}

function refreshBadge(model: CustomerDetail["semanticModels"][number]): { status: FleetStatus; label: string } | null {
  // Judged by the refresh record. A model without one has not refreshed and has no schedule; nothing is expected of it.
  if (model.lastRefreshStatus === "Failed") return { status: "failed", label: "Refresh failed" }
  if (model.lastRefreshStatus === "Completed") return { status: "succeeded", label: "Refreshed" }
  if (model.lastRefreshStatus) return { status: "unknown", label: model.lastRefreshStatus }
  return null
}

/** The packs there are, each with a switch that says whether this customer has it. Nothing in Power BI changes. */
function Packs({ customerId, name, packs, canEdit }: { customerId: string; name: string; packs: NonNullable<CustomerDetail["packs"]>; canEdit: boolean }) {
  const give = useMutation({ mutationFn: (change: { packId: string; given: boolean }) => givePack(change.packId, customerId, change.given) })

  return (
    <Section id="packs" title="Packs" count={packs.filter((x) => x.given).length}>
      <p className="max-w-[62ch] type-ui text-ink-soft">
        A pack this customer was given is expected of it, on top of the standard set. Giving or taking one changes
        nothing in Power BI.
      </p>
      <ul className="divide-y divide-line border-y border-line">
        {packs.map((pack) => (
          <li key={pack.id} className="flex flex-wrap items-center justify-between gap-x-6 gap-y-1 py-2.5">
            <span className="flex min-w-0 flex-wrap items-baseline gap-x-3">
              <Link
                to="/catalog/pack/$packId"
                params={{ packId: pack.id }}
                className="type-ui font-medium text-ink underline-offset-4 hover:underline"
              >
                {pack.name}
              </Link>
              <span className={pack.given && pack.has < pack.items ? "type-caption font-medium text-attention-fg" : "type-caption text-ink-muted"}>
                {pack.given || pack.has > 0
                  ? `Has ${pack.has.toLocaleString("en")} of ${pack.items.toLocaleString("en")}${!pack.given ? " without the pack" : ""}`
                  : `${pack.items.toLocaleString("en")} ${pack.items === 1 ? "item" : "items"}`}
              </span>
            </span>
            <Switch
              checked={pack.given}
              disabled={!canEdit || give.isPending}
              aria-label={`${name} has the pack ${pack.name}`}
              onCheckedChange={(on) => give.mutate({ packId: pack.id, given: on })}
            />
          </li>
        ))}
      </ul>
      {give.isError ? (
        <p role="alert" className="type-caption text-critical-fg">
          {give.error.message}
        </p>
      ) : null}
    </Section>
  )
}

/** How this customer's reports were used in the last four weeks. Loaded beside the page; the page never waits for it. */
function Usage({ usage, owner }: { usage: CustomerUsage; owner: boolean }) {
  const used = usage.reports.filter((x) => opened(x.counts) > 0).length
  const daysWithUse = usage.days.filter((x) => opened(x.counts) > 0).length
  return (
    <section aria-labelledby="usage" className="flex max-w-5xl flex-col gap-3">
      <h2 id="usage" className="type-subtitle">
        Usage in the last four weeks
      </h2>
      <ReadingNote reading={usage.reading} owner={owner} />
      <dl className="flex flex-wrap gap-x-10 gap-y-3">
        {[
          { label: "Times opened", value: opened(usage.totals).toLocaleString("en") },
          { label: "Days with use", value: daysWithUse.toLocaleString("en") },
          { label: "Reports opened", value: `${used.toLocaleString("en")} of ${usage.reports.length.toLocaleString("en")}` },
        ].map((figure) => (
          <div key={figure.label} className="flex flex-col">
            <dt className="type-caption text-ink-muted">{figure.label}</dt>
            <dd className="type-title" data-numeric>
              {figure.value}
            </dd>
          </div>
        ))}
      </dl>
      <DayStrip days={usage.days} label="Times anything of this customer's was opened, each day" />
    </section>
  )
}

/** How old the customer's data is, and what holds it back. Nothing is said for a customer whose data reads live. */
function DataAge({ freshness }: { freshness: Freshness | null | undefined }) {
  if (!freshness || freshness.status === "NotApplicable") return null
  if (freshness.status === "Unknown" || freshness.ageHours == null || !freshness.dataAsOf) {
    return (
      <p className="max-w-[62ch] type-ui text-ink-soft">
        How old its data is is not known yet: {freshness.oldest ?? "a semantic model"} has not been seen to refresh successfully.
      </p>
    )
  }

  return (
    <p className="max-w-[62ch] type-ui text-ink-soft">
      Its data is <FreshnessText freshness={freshness} className="font-medium" />: as of {asOf(freshness.dataAsOf)}, when{" "}
      {freshness.oldest} last refreshed.
    </p>
  )
}

/** How often one report was opened, and when last. Blank while usage is loading, so a number never flickers to zero. */
function UsageCell({ usage, known }: { usage: CustomerUsage["reports"][number] | undefined; known: boolean }) {
  if (!known) return <TableCell />

  const times = usage ? opened(usage.counts) : 0
  return (
    <TableCell className="whitespace-nowrap text-right">
      <span className="type-data" data-numeric>
        {times.toLocaleString("en")}
      </span>
      <span className="block type-caption text-ink-muted">{usage?.lastOpened ? `Last ${day(usage.lastOpened)}` : "Not in four weeks"}</span>
    </TableCell>
  )
}

function CustomerPage() {
  const { customerId } = Route.useParams()
  const { operator } = Route.useRouteContext()
  const detail = useQuery(customerQuery(customerId))
  const usage = useQuery(customerUsageQuery(customerId))
  const usageOf = new Map((usage.data?.reports ?? []).map((x) => [x.reportId, x]))

  const back = (
    <Link to="/" className="inline-flex items-center gap-1.5 self-start type-ui text-ink-soft hover:text-ink">
      <ArrowLeftIcon aria-hidden className="size-4" />
      Fleet
    </Link>
  )

  if (detail.isPending) {
    return (
      <div className="flex flex-col gap-6 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
        {back}
        <Skeleton className="h-72 w-full max-w-5xl" />
      </div>
    )
  }

  if (detail.isError || detail.data === null) {
    return (
      <div className="flex flex-col gap-6 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
        {back}
        {detail.isError ? (
          <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read this customer" className="max-w-3xl">
            The server did not answer. Reload the page to try again.
          </EmptyState>
        ) : (
          <EmptyState icon={SearchXIcon} title="No such customer" className="max-w-3xl">
            It may have gone when the naming rule changed. Go back to the fleet to find it.
          </EmptyState>
        )}
      </div>
    )
  }

  const { customer, missingStandard, workspaces, reports, semanticModels, connections, access } = detail.data
  const packs = detail.data.packs ?? []
  const ungiven = detail.data.ungiven ?? []
  const workspaceName = new Map(workspaces.map((x) => [x.id, x.name]))

  return (
    <div className="flex flex-col gap-10 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-col gap-3">
        {back}
        <div className="flex flex-wrap items-center gap-3">
          <h1 className="type-title">{customer.name}</h1>
          <StatusBadge {...HEALTH[customer.status]} />
          {customer.environments.map((environment) => (
            <Badge key={environment} variant="outline">
              {environment}
            </Badge>
          ))}
        </div>
        <p className="max-w-[62ch] type-ui text-ink-soft">{reasonText(customer)}</p>
        <DataAge freshness={customer.freshness} />
        {customer.reasons.length > 0 ? (
          <Link
            to="/findings"
            search={{ q: customer.name }}
            className="w-fit type-ui text-blue underline underline-offset-4 hover:text-blue-deep"
          >
            See its findings
          </Link>
        ) : null}
        <div className="flex flex-col gap-2">
          {customer.reasons.length > 0 ? (
            <PlanButton request={{ kind: "Repair", customerId }} hint="Writes a plan for what a change can fix. You read it before anything happens.">
              Plan a repair
            </PlanButton>
          ) : null}
          <PlanButton request={{ kind: "Offboard", customerId }} hint="Writes a plan you can read first. Nothing is removed by writing it.">
            Plan offboarding
          </PlanButton>
        </div>
      </header>

      {missingStandard.length > 0 && reports.length > 0 ? (
        <Section id="missing" title={missingStandard.some((x) => x.pack) ? "Missing items" : "Missing standard items"} count={missingStandard.length}>
          <ul className="divide-y divide-line border-y border-line">
            {missingStandard.map((item) => (
              <li key={`${item.kind}:${item.name}:${item.environment ?? ""}`} className="flex flex-wrap items-baseline justify-between gap-x-6 py-2">
                <Link
                  to="/catalog/item"
                  search={{ name: item.name, kind: item.kind }}
                  className="type-ui font-medium text-ink underline-offset-4 hover:underline"
                >
                  {item.name}
                </Link>
                <span className="type-caption text-ink-muted">
                  {KIND[item.kind].one}
                  {item.environment ? `, missing in ${item.environment}` : ""}
                  {item.pack ? `, from the pack ${item.pack}` : ""}
                </span>
              </li>
            ))}
          </ul>
        </Section>
      ) : null}

      {packs.length > 0 ? <Packs customerId={customerId} name={customer.name} packs={packs} canEdit={operator.role !== "Viewer"} /> : null}

      {ungiven.length > 0 ? (
        <Section id="ungiven" title="From a pack it was not given" count={ungiven.length}>
          <p className="max-w-[62ch] type-ui text-ink-soft">
            It has these, and they belong to a pack it was not given. Give it the pack above if it should have them.
          </p>
          <ul className="divide-y divide-line border-y border-line">
            {ungiven.map((item) => (
              <li key={`${item.kind}:${item.name}`} className="flex flex-wrap items-baseline justify-between gap-x-6 py-2">
                <Link
                  to="/catalog/item"
                  search={{ name: item.name, kind: item.kind }}
                  className="type-ui font-medium text-ink underline-offset-4 hover:underline"
                >
                  {item.name}
                </Link>
                <span className="type-caption text-ink-muted">
                  {KIND[item.kind].one}, in {item.packs.join(", ")}
                </span>
              </li>
            ))}
          </ul>
        </Section>
      ) : null}

      <Section id="workspaces" title="Workspaces" count={workspaces.length}>
        <Sheet>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Workspace</TableHead>
                <TableHead className="text-right">Reports</TableHead>
                <TableHead className="text-right">Models</TableHead>
                <TableHead>Power BI</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {workspaces.map((workspace) => (
                <TableRow key={workspace.id}>
                  <TableCell className="type-data text-ink">{workspace.name}</TableCell>
                  <TableCell className="text-right type-data" data-numeric>{workspace.reports.toLocaleString("en")}</TableCell>
                  <TableCell className="text-right type-data" data-numeric>{workspace.semanticModels.toLocaleString("en")}</TableCell>
                  <TableCell><Portal href={workspace.portalUrl} label={workspace.name} /></TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Sheet>
      </Section>

      <Section id="models" title="Semantic models" count={semanticModels.length}>
        {semanticModels.length === 0 ? (
          <EmptyState icon={SearchXIcon} title="No semantic models">
            This customer's workspaces hold no semantic models.
          </EmptyState>
        ) : (
          <Sheet>
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Model</TableHead>
                  <TableHead>Refresh</TableHead>
                  <TableHead>Last refresh</TableHead>
                  <TableHead>Reads from</TableHead>
                  <TableHead>Power BI</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {semanticModels.map((model) => {
                  const badge = refreshBadge(model)
                  return (
                    <TableRow key={model.id}>
                      <TableCell className="font-medium text-ink">{model.name}</TableCell>
                      <TableCell>
                        <div className="flex flex-col items-start gap-1">
                          {badge ? <StatusBadge size="sm" {...badge} /> : <span className="type-ui text-ink-muted">No refresh on record</span>}
                          {model.refreshScheduleEnabled === false ? (
                            <span className="type-caption text-attention-fg">Schedule switched off</span>
                          ) : null}
                        </div>
                      </TableCell>
                      <TableCell className="whitespace-nowrap text-ink-soft">{model.lastRefreshAt ? when(model.lastRefreshAt) : ""}</TableCell>
                      <TableCell><PointsAt value={model.dataSource} /></TableCell>
                      <TableCell><Portal href={model.portalUrl} label={model.name} /></TableCell>
                    </TableRow>
                  )
                })}
              </TableBody>
            </Table>
          </Sheet>
        )}
      </Section>

      {usage.data ? <Usage usage={usage.data} owner={operator.role === "Owner"} /> : null}

      <Section id="reports" title="Reports" count={reports.length}>
        {reports.length === 0 ? (
          <EmptyState icon={SearchXIcon} tone="attention" title="No reports">
            This customer's workspaces hold no reports. It may not have been fully set up.
          </EmptyState>
        ) : (
          <Sheet>
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Report</TableHead>
                  <TableHead>Kind</TableHead>
                  <TableHead>Workspace</TableHead>
                  <TableHead>Changed</TableHead>
                  <TableHead className="text-right">Opened, 4 weeks</TableHead>
                  <TableHead>Power BI</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {reports.map((report) => (
                  <TableRow key={report.id}>
                    <TableCell>
                      <div className="flex flex-col items-start">
                        <span className="font-medium text-ink">{report.name}</span>
                        {/* A report no rule or pack names is the customer's own, and can be made standard for everyone. */}
                        {!report.expected ? (
                          <Link
                            to="/catalog/promote"
                            search={{ report: report.id }}
                            className="type-caption text-blue underline underline-offset-4 hover:text-blue-deep"
                            aria-label={`Make ${report.name} standard`}
                          >
                            Make standard
                          </Link>
                        ) : null}
                      </div>
                    </TableCell>
                    <TableCell>{report.kind === "Paginated" ? "Paginated" : "Power BI"}</TableCell>
                    <TableCell className="type-data text-ink-soft">{workspaceName.get(report.workspaceId)}</TableCell>
                    <TableCell className="whitespace-nowrap text-ink-soft">{report.modifiedAt ? when(report.modifiedAt) : "Not known"}</TableCell>
                    <UsageCell usage={usageOf.get(report.id)} known={usage.data != null} />
                    <TableCell><Portal href={report.portalUrl} label={report.name} /></TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </Sheet>
        )}
      </Section>

      <Section id="connections" title="Connections" count={connections.length}>
        {connections.length === 0 ? (
          <EmptyState icon={SearchXIcon} tone="attention" title="No connection found for this customer">
            None of the imported connections is used by its semantic models or named after its workspace. The
            connection may be missing, or on a gateway this sign-in cannot see.
          </EmptyState>
        ) : (
          <Sheet>
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Connection</TableHead>
                  <TableHead>Type</TableHead>
                  <TableHead>Points at</TableHead>
                  <TableHead>Credential</TableHead>
                  <TableHead>Known from</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {connections.map((connection) => (
                  <TableRow key={connection.id}>
                    <TableCell className="type-data text-ink">{connection.name}</TableCell>
                    <TableCell>{connection.type}</TableCell>
                    <TableCell><PointsAt value={connection.path} /></TableCell>
                    <TableCell>{connection.credentialType ?? "Not known"}</TableCell>
                    <TableCell>
                      {connection.matchedBy === "lineage" ? (
                        <Badge variant="teal">Used by a model</Badge>
                      ) : (
                        <Badge variant="outline">Its name</Badge>
                      )}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </Sheet>
        )}
      </Section>

      <Section id="access" title="Access" count={access.length}>
        <Sheet>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Who</TableHead>
                <TableHead>Kind</TableHead>
                <TableHead>Role</TableHead>
                <TableHead>Workspace</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {access.map((entry, i) => (
                <TableRow key={`${entry.workspace}-${entry.displayName}-${i}`}>
                  <TableCell className="font-medium text-ink">{entry.displayName}</TableCell>
                  <TableCell>{entry.kind === "App" ? "Application" : entry.kind}</TableCell>
                  <TableCell>{entry.role}</TableCell>
                  <TableCell className="type-data text-ink-soft">{entry.workspace}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Sheet>
      </Section>
    </div>
  )
}
