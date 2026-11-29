import {
  Badge,
  Button,
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuTrigger,
  EmptyState,
  Input,
  StatusBadge,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
  Tabs,
  TabsList,
  TabsTrigger,
  type Wave,
  WaveTrack,
} from "@pbi-ops/ui"
import {
  ArrowUpIcon,
  BanIcon,
  ClockAlertIcon,
  EllipsisIcon,
  SearchIcon,
  SearchXIcon,
  UnplugIcon,
} from "lucide-react"
import * as React from "react"
import { CUSTOMERS } from "./data"
import { Block, Section } from "./section"

const LATEST = "1.2.0"

type Scope = "all" | "attention" | "outdated"

function CustomersTable() {
  const [query, setQuery] = React.useState("")
  const [scope, setScope] = React.useState<Scope>("all")

  const rows = CUSTOMERS.filter((c) => {
    const q = query.trim().toLowerCase()
    if (q && !`${c.name} ${c.slug} ${c.tags.join(" ")}`.toLowerCase().includes(q)) return false
    if (scope === "attention") return c.health !== "healthy"
    if (scope === "outdated") return c.release !== LATEST
    return true
  })

  return (
    <div className="overflow-hidden rounded-md border border-line bg-surface">
      <div className="flex flex-wrap items-center gap-3 border-b border-line p-3">
        <div className="relative min-w-52 flex-1 sm:max-w-xs">
          <SearchIcon aria-hidden className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-ink-muted" />
          <Input
            type="search"
            aria-label="Search customers"
            placeholder="Search name, slug or tag"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            className="pl-9"
          />
        </div>
        <Tabs value={scope} onValueChange={(v) => setScope(v as Scope)}>
          <TabsList aria-label="Scope">
            <TabsTrigger value="all">All</TabsTrigger>
            <TabsTrigger value="attention">Needs attention</TabsTrigger>
            <TabsTrigger value="outdated">Outdated</TabsTrigger>
          </TabsList>
        </Tabs>
        <span data-numeric className="ml-auto type-caption text-ink-muted">
          {rows.length} of {CUSTOMERS.length} shown
        </span>
      </div>

      {rows.length === 0 ? (
        <div className="p-5">
          <EmptyState
            icon={SearchXIcon}
            title="No customers match"
            className="border-0 p-0"
            action={
              <Button
                variant="outline"
                size="sm"
                onClick={() => {
                  setQuery("")
                  setScope("all")
                }}
              >
                Clear search and scope
              </Button>
            }
          >
            Nothing matches “{query.trim() || scope}”. Customers are matched on name, slug and tag.
          </EmptyState>
        </div>
      ) : (
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>Customer</TableHead>
              <TableHead>Tags</TableHead>
              <TableHead>Release</TableHead>
              <TableHead>Health</TableHead>
              <TableHead>Last refresh</TableHead>
              <TableHead className="w-10">
                <span className="sr-only">Actions</span>
              </TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {rows.map((c) => (
              <TableRow key={c.slug}>
                <TableCell>
                  <div className="flex flex-col">
                    <a href={`#${c.slug}`} onClick={(e) => e.preventDefault()} className="font-medium text-ink hover:underline">
                      {c.name}
                    </a>
                    <span className="type-data text-ink-muted">{c.slug}</span>
                  </div>
                </TableCell>
                <TableCell>
                  <div className="flex gap-1">
                    {c.tags.map((t) => (
                      <Badge key={t} variant="outline">
                        {t}
                      </Badge>
                    ))}
                  </div>
                </TableCell>
                <TableCell>
                  <span className="flex items-center gap-2">
                    <span className="type-data">{c.release}</span>
                    {c.release !== LATEST ? (
                      <span className="inline-flex items-center gap-0.5 type-label text-ink-muted">
                        <ArrowUpIcon aria-hidden className="size-3" />
                        {LATEST} available
                      </span>
                    ) : null}
                  </span>
                </TableCell>
                <TableCell>
                  <StatusBadge status={c.health} label={c.healthLabel} />
                </TableCell>
                <TableCell>
                  <span className={c.stale ? "inline-flex items-center gap-1.5 text-attention-fg" : "text-ink-soft"}>
                    {c.stale ? <ClockAlertIcon aria-hidden className="size-3.5" /> : null}
                    {c.lastRefresh}
                    {c.stale ? ", stale" : ""}
                  </span>
                </TableCell>
                <TableCell>
                  <DropdownMenu>
                    <DropdownMenuTrigger asChild>
                      <Button variant="ghost" size="icon-sm" aria-label={`Actions for ${c.name}`}>
                        <EllipsisIcon aria-hidden />
                      </Button>
                    </DropdownMenuTrigger>
                    <DropdownMenuContent align="end">
                      <DropdownMenuItem>Open customer</DropdownMenuItem>
                      <DropdownMenuItem>Refresh now</DropdownMenuItem>
                      <DropdownMenuItem>Preview reconcile</DropdownMenuItem>
                    </DropdownMenuContent>
                  </DropdownMenu>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
    </div>
  )
}

const STOPPED: Wave[] = [
  { label: "Canary", size: 1, done: 1, state: "done" },
  { label: "Early", size: 5, done: 5, state: "done" },
  { label: "Wide", size: 25, done: 9, failed: 3, state: "stopped" },
  { label: "Remaining", size: 469, done: 0, state: "pending" },
]

const GATED: Wave[] = [
  { label: "Canary", size: 1, done: 1, state: "done" },
  { label: "Early", size: 5, done: 5, state: "done" },
  { label: "Wide", size: 25, done: 25, failed: 1, state: "done" },
  { label: "Remaining", size: 469, done: 0, state: "gate" },
]

export function DashboardSection() {
  return (
    <Section
      id="dashboard"
      title={
        <>
          Built for five hundred. <strong className="font-semibold">Readable for one.</strong>
        </>
      }
      lead="Dashboard patterns keep the shell familiar: a rail for navigation, a toolbar over what it filters, a table for the detail. The fleet grid and the wave track at the top of this page are the two patterns that are PBI-Ops's own."
    >
      <Block
        title="Customers table"
        note="Search and scope sit directly over the rows they filter, with the count beside them. Versions and slugs are mono; an outdated release says what is available instead of turning a colour."
      >
        <CustomersTable />
      </Block>

      <Block
        title="Rollout states"
        note="The same track, stopped by a failure rule and waiting at an approval gate. Failures stack at the end of a wave's fill in red."
      >
        <div className="grid gap-6 xl:grid-cols-2">
          <div className="flex min-w-0 flex-col gap-4 rounded-md border border-line bg-surface p-5">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <h4 className="type-ui font-semibold">Stopped: failure rate over 5%</h4>
              <Button size="sm" variant="outline">
                Retry 3 failed
              </Button>
            </div>
            <WaveTrack waves={STOPPED} />
          </div>
          <div className="flex min-w-0 flex-col gap-4 rounded-md border border-line bg-surface p-5">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <h4 className="type-ui font-semibold">Waiting for approval</h4>
              <Button size="sm">Approve final wave</Button>
            </div>
            <WaveTrack waves={GATED} />
          </div>
        </div>
      </Block>

      <Block
        title="Honest states"
        note="Unknown, stale and unsupported are states the product has to show plainly. Each one says what is true and what to do about it."
      >
        <div className="grid gap-4 md:grid-cols-3">
          <EmptyState
            icon={BanIcon}
            title="Not supported for this identity"
            action={
              <Button variant="link" size="sm">
                See the compatibility matrix
              </Button>
            }
          >
            PBIP deployment uses the Fabric REST API, which service principal profiles cannot call. Switch this customer
            to a dedicated service principal to enable it.
          </EmptyState>
          <EmptyState
            icon={ClockAlertIcon}
            tone="attention"
            title="Telemetry is 26 hours old"
            action={
              <Button variant="outline" size="sm">
                Scan now
              </Button>
            }
          >
            The last successful scan of Ember Clinics was yesterday at 09:14. Health is shown as unknown until a scan
            succeeds.
          </EmptyState>
          <EmptyState
            icon={UnplugIcon}
            tone="critical"
            title="Could not load refresh history"
            action={
              <Button variant="outline" size="sm">
                Try again
              </Button>
            }
          >
            Power BI answered 403 for this workspace. The service principal may have lost its workspace role.
          </EmptyState>
        </div>
      </Block>
    </Section>
  )
}
