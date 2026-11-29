import type { Capability, Connection, EstateSummary, Installation } from "@pbi-ops/api-client"
import {
  Button,
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
  EmptyState,
  type FleetStatus,
  Skeleton,
  Input,
  Label,
  StatusBadge,
  Switch,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useRouteContext, useRouter } from "@tanstack/react-router"
import { PlugIcon, ServerOffIcon } from "lucide-react"
import * as React from "react"
import { FormError } from "@/auth/form-error"
import { ChangeSignIn, identityOf, MODE_SUMMARY, ModeChoice, saveMode, saveUsageReading } from "@/fleet/connection"
import {
  api,
  capacitiesQuery,
  connectionQuery,
  estateQuery,
  installationQuery,
  plansQuery,
  renameTenant,
  tenantsQuery,
  queryClient,
  type ServerState,
  useServerState,
} from "@/lib/api"

export const Route = createFileRoute("/_app/system")({
  head: () => ({ meta: [{ title: "System · PBI-Ops" }] }),
  component: System,
})

interface Row {
  name: string
  status: FleetStatus
  label: string
  detail?: React.ReactNode
}

const ROW_CLASS = "grid min-h-12 grid-cols-[7rem_minmax(0,1fr)] items-center gap-4 py-2.5"

function RuledRows({ rows }: { rows: Row[] }) {
  return (
    <dl className="divide-y divide-line border-y border-line">
      {rows.map((row) => (
        <div key={row.name} className={ROW_CLASS}>
          <dt className="type-ui text-ink-soft">{row.name}</dt>
          <dd className="flex flex-wrap items-center gap-x-4 gap-y-1.5">
            <StatusBadge status={row.status} label={row.label} />
            {row.detail ? <span className="min-w-0 type-ui wrap-anywhere text-ink-muted">{row.detail}</span> : null}
          </dd>
        </div>
      ))}
    </dl>
  )
}

function SkeletonRows({ names }: { names: string[] }) {
  return (
    <dl className="divide-y divide-line border-y border-line">
      {names.map((name) => (
        <div key={name} className={ROW_CLASS}>
          <dt className="type-ui text-ink-soft">{name}</dt>
          <dd>
            <Skeleton className="h-6 w-28" />
          </dd>
        </div>
      ))}
    </dl>
  )
}

/* --------------------------------- System --------------------------------- */

function setupRow(
  installation: Installation | undefined,
  connection: Connection | null | undefined,
  estate: EstateSummary | undefined
): Row {
  if (!installation) return { name: "Setup", status: "unknown", label: "Unknown", detail: "Could not read the installation." }
  if (installation.setupCompletedAt) return { name: "Setup", status: "succeeded", label: "Completed" }
  if (connection && connection.scope.length === 0) {
    return {
      name: "Setup",
      status: "action",
      label: "Needs a scope",
      detail: (
        <Link to="/setup/scope" className="text-blue underline underline-offset-4 hover:text-blue-deep">
          Choose what to read
        </Link>
      ),
    }
  }
  if (connection && !estate?.lastImportedAt) {
    return {
      name: "Setup",
      status: "action",
      label: "Needs an import",
      detail: (
        <Link to="/setup/import" className="text-blue underline underline-offset-4 hover:text-blue-deep">
          Import your fleet
        </Link>
      ),
    }
  }
  // Nothing was found, so there are no customers to review: the next step is to say how workspaces are named.
  if (connection && !estate?.namingRuleConfirmed && estate?.workspaces === 0) {
    return {
      name: "Setup",
      status: "action",
      label: "Needs a naming rule",
      detail: (
        <Link to="/setup/customers" className="text-blue underline underline-offset-4 hover:text-blue-deep">
          Name your workspaces
        </Link>
      ),
    }
  }
  if (connection && !estate?.namingRuleConfirmed) {
    return {
      name: "Setup",
      status: "action",
      label: "Needs a review",
      detail: (
        <Link to="/setup/customers" className="text-blue underline underline-offset-4 hover:text-blue-deep">
          Review your customers
        </Link>
      ),
    }
  }
  // A rule with no customer under it yet: the fleet page says what makes the first one.
  if (connection && estate?.customers === 0) {
    return {
      name: "Setup",
      status: "pending",
      label: "Naming rule set",
      detail: (
        <Link to="/" className="text-blue underline underline-offset-4 hover:text-blue-deep">
          Build your fleet
        </Link>
      ),
    }
  }
  if (connection) {
    return {
      name: "Setup",
      status: "pending",
      label: "Customers confirmed",
      detail: (
        <Link to="/" className="text-blue underline underline-offset-4 hover:text-blue-deep">
          Open the fleet
        </Link>
      ),
    }
  }
  return {
    name: "Setup",
    status: "action",
    label: "Needs a connection",
    detail: (
      <Link to="/setup/connect" className="text-blue underline underline-offset-4 hover:text-blue-deep">
        Continue setup
      </Link>
    ),
  }
}

function powerBiRow(connection: Connection | null | undefined): Row {
  if (connection === undefined) return { name: "Power BI", status: "unknown", label: "Unknown", detail: "Could not read the connection." }
  if (connection === null) return { name: "Power BI", status: "pending", label: "Not connected" }
  // Said here too, on the page about the installation: who it works as, and what it may do.
  return {
    name: "Power BI",
    status: connection.isReady ? "healthy" : "action",
    label: connection.isReady ? connection.displayName : "Connection needs attention",
    detail:
      connection.kind === "Simulator"
        ? "Simulated data. Nothing leaves this machine."
        : `${identityOf(connection)}. ${MODE_SUMMARY[connection.effectiveMode ?? connection.mode]}`,
  }
}

function systemRows(
  state: Extract<ServerState, { status: unknown }>,
  installation: Installation | undefined,
  connection: Connection | null | undefined,
  estate: EstateSummary | undefined
): Row[] {
  const { status } = state
  const databaseUp = status.database === "ok"
  return [
    { name: "Server", status: "healthy", label: "Running", detail: <span className="type-data">Version {status.version}</span> },
    databaseUp
      ? { name: "Database", status: "healthy", label: "Connected" }
      : {
          name: "Database",
          status: "failed",
          label: "Unavailable",
          detail: "The server is up but cannot reach PostgreSQL. Check that the database is running.",
        },
    databaseUp
      ? setupRow(installation, connection, estate)
      : { name: "Setup", status: "unknown", label: "Unknown", detail: "Needs the database." },
    databaseUp ? powerBiRow(connection) : { name: "Power BI", status: "unknown", label: "Unknown", detail: "Needs the database." },
  ]
}

/* ------------------------------- Connection ------------------------------- */

const CAPABILITY_COPY: Record<string, { name: string; unlocks: string }> = {
  "sign-in": { name: "Sign-in", unlocks: "PBI-Ops can get a token for this identity." },
  capacities: { name: "Capacities", unlocks: "Lists capacities, so you can choose what to import." },
  inventory: { name: "Inventory", unlocks: "Lists workspaces, reports, semantic models and access." },
  gateways: { name: "Gateways", unlocks: "Lists data gateways." },
  connections: { name: "Connections", unlocks: "Lists the connections your models and reports use." },
}

const CAPABILITY_STATUS: Record<Capability["status"], { status: FleetStatus; label: string }> = {
  Ok: { status: "healthy", label: "Works" },
  Failed: { status: "failed", label: "Does not work" },
  Unknown: { status: "unknown", label: "Not checked" },
}

function capabilityRows(connection: Connection): Row[] {
  return connection.capabilities.map((capability) => {
    const copy = CAPABILITY_COPY[capability.key] ?? { name: capability.key, unlocks: "" }
    return {
      name: copy.name,
      ...CAPABILITY_STATUS[capability.status],
      // What the source actually answered says more than what the capability is for.
      detail: capability.detail || copy.unlocks,
    }
  })
}

function Disconnect({ connection }: { connection: Connection }) {
  const router = useRouter()
  const disconnect = useMutation({
    mutationFn: () => api.DELETE("/api/connection"),
    onSuccess: async () => {
      // Where other tenants remain, the app starts again in one of them; with none left, connecting is next.
      const left = await queryClient.fetchQuery({ ...tenantsQuery, staleTime: 0 })
      if (left.length > 0) {
        window.location.assign("/")
        return
      }

      queryClient.setQueryData(connectionQuery.queryKey, null)
      queryClient.removeQueries({ queryKey: capacitiesQuery.queryKey })
      await router.navigate({ to: "/setup/connect" })
    },
  })

  return (
    <Dialog>
      <DialogTrigger asChild>
        <Button variant="outline" size="sm">
          Disconnect
        </Button>
      </DialogTrigger>
      <DialogContent showCloseButton={false}>
        <DialogHeader>
          <DialogTitle>Disconnect {connection.displayName.toLowerCase()}?</DialogTitle>
          <DialogDescription>
            PBI-Ops forgets this tenant and everything imported or decided for it. Nothing in Power BI is touched, any
            other tenants stay as they are, and you can connect again at any time.
          </DialogDescription>
        </DialogHeader>
        <DialogFooter>
          <DialogClose asChild>
            <Button variant="outline">Keep it</Button>
          </DialogClose>
          <Button variant="destructive" onClick={() => disconnect.mutate()} disabled={disconnect.isPending}>
            {disconnect.isPending ? "Disconnecting" : "Disconnect"}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

/** What PBI-Ops may do through the connection: stated for everyone, changed by an owner. */
function ModeSection({ connection, owner }: { connection: Connection; owner: boolean }) {
  const [chosen, setChosen] = React.useState(connection.mode)
  const save = useMutation({
    mutationFn: () => saveMode(chosen),
    onSuccess: async (updated) => {
      queryClient.setQueryData(connectionQuery.queryKey, updated)
      // Every screen that offers a change asks the plans whether it can be applied.
      await queryClient.invalidateQueries({ queryKey: plansQuery.queryKey })
    },
  })

  return (
    <form
      className="mt-3 flex flex-col gap-3"
      onSubmit={(event) => {
        event.preventDefault()
        if (chosen !== connection.mode) save.mutate()
      }}
    >
      <h3 className="type-ui font-semibold">What PBI-Ops may do</h3>
      <ModeChoice value={chosen} onChange={setChosen} disabled={!owner || save.isPending} />
      {connection.serverLimit ? (
        <p className="max-w-[62ch] type-ui text-ink-soft">
          {connection.serverLimit} In effect: {MODE_SUMMARY[connection.effectiveMode ?? connection.mode].toLowerCase()}
        </p>
      ) : null}
      {save.isError ? <FormError>{save.error.message}</FormError> : null}
      {owner ? (
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <Button type="submit" variant="outline" disabled={chosen === connection.mode || save.isPending}>
            {save.isPending ? "Saving" : "Save"}
          </Button>
          <p className="type-caption text-ink-muted" aria-live="polite">
            {chosen === connection.mode ? "This is how it is set now." : "Not saved yet."}
          </p>
        </div>
      ) : (
        <p className="type-caption text-ink-muted">Only an owner can change this.</p>
      )}
    </form>
  )
}

/** An owner's choice whether imports read the activity log. It takes effect with the next import, and nothing is sent now. */
function UsageSection({ connection, owner }: { connection: Connection; owner: boolean }) {
  const reads = connection.readsUsage ?? true
  const save = useMutation({
    mutationFn: (read: boolean) => saveUsageReading(read),
    onSuccess: async (updated) => {
      queryClient.setQueryData(connectionQuery.queryKey, updated)
      await queryClient.invalidateQueries({ queryKey: ["usage"] })
      await queryClient.invalidateQueries({ queryKey: ["findings"] })
    },
  })

  return (
    <div id="usage" className="mt-3 flex flex-col gap-2">
      <h3 className="type-ui font-semibold">How often reports are opened</h3>
      <div className="flex items-start gap-3">
        <Switch
          id="reads-usage"
          className="mt-0.5"
          checked={reads}
          disabled={!owner || save.isPending}
          onCheckedChange={(read) => save.mutate(read)}
        />
        <label htmlFor="reads-usage" className="flex max-w-[62ch] flex-col gap-0.5">
          <span className="type-ui text-ink">Read Power BI's activity log with each import</span>
          <span className="type-caption text-ink-muted">
            Only counts are kept: how often each report was opened each day, and by how many people. Who opened it is
            never stored. Switched off, only the embed tokens and exports PBI-Ops hands out are counted.
          </span>
        </label>
      </div>
      {save.isError ? <FormError>{save.error.message}</FormError> : null}
      {owner ? null : <p className="type-caption text-ink-muted">Only an owner can change this.</p>}
    </div>
  )
}

/** The tenant's name, as the switcher shows it. An owner can change it. */
function TenantName({ connection, owner }: { connection: Connection; owner: boolean }) {
  const [editing, setEditing] = React.useState(false)
  const [name, setName] = React.useState(connection.displayName)
  const save = useMutation({ mutationFn: () => renameTenant(connection.id, name), onSuccess: () => setEditing(false) })

  if (!editing) {
    return (
      <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
        <p className="type-ui text-ink-soft">
          Tenant: <span className="font-medium text-ink">{connection.displayName}</span>
        </p>
        {owner ? (
          <Button
            variant="outline"
            size="xs"
            onClick={() => {
              setName(connection.displayName)
              setEditing(true)
            }}
          >
            Rename
          </Button>
        ) : null}
      </div>
    )
  }

  return (
    <form
      aria-label="Rename the tenant"
      className="flex flex-col gap-2"
      onSubmit={(event) => {
        event.preventDefault()
        save.mutate()
      }}
    >
      <Label htmlFor="tenant-name">Tenant name</Label>
      <div className="flex flex-wrap items-center gap-2">
        <Input id="tenant-name" className="max-w-xs" maxLength={200} value={name} onChange={(event) => setName(event.target.value)} />
        <Button type="submit" variant="outline" disabled={save.isPending || name.trim() === ""}>
          {save.isPending ? "Saving" : "Save"}
        </Button>
        <Button type="button" variant="ghost" onClick={() => setEditing(false)}>
          Cancel
        </Button>
      </div>
      {save.isError ? <FormError>{save.error.message}</FormError> : null}
    </form>
  )
}

function ConnectionSection({ connection, owner }: { connection: Connection; owner: boolean }) {
  const real = connection.kind !== "Simulator"
  return (
    <section aria-labelledby="connection" className="flex max-w-3xl flex-col gap-3">
      <div className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
        <h2 id="connection" className="type-subtitle">
          Connection
        </h2>
        <div className="flex flex-wrap gap-2">
          {real && owner ? <ChangeSignIn connection={connection} /> : null}
          <Disconnect connection={connection} />
        </div>
      </div>
      <p className="max-w-[62ch] type-ui text-ink-soft">
        {real
          ? `${identityOf(connection)}. This is what that identity can read. PBI-Ops reads only capacities that are in scope, and changes nothing outside them.`
          : "What this connection can read. The demo fleet lives on this machine, so plans can always be applied to it."}
      </p>

      <TenantName connection={connection} owner={owner} />

      <RuledRows rows={capabilityRows(connection)} />

      {real ? <ModeSection connection={connection} owner={owner} /> : null}

      <UsageSection connection={connection} owner={owner} />

      {/* The stored choice, not a fresh list: opening this page asks Power BI nothing. */}
      <div className="mt-3 flex items-baseline justify-between gap-4">
        <h3 className="type-ui font-semibold">Capacities in scope</h3>
        <Link to="/setup/scope" className="type-ui text-blue underline underline-offset-4 hover:text-blue-deep">
          Change scope
        </Link>
      </div>
      {connection.scope.length === 0 ? (
        <p className="border-y border-line py-3 type-ui text-ink-soft">None chosen yet, so nothing is read.</p>
      ) : (
        <ul className="divide-y divide-line border-y border-line">
          {connection.scope.map((capacity) => (
            <li key={capacity.id} className="flex min-h-12 flex-wrap items-baseline gap-x-3 gap-y-1 py-2.5">
              <span className="type-data text-ink">{capacity.name}</span>
              <span className="type-caption text-ink-muted">
                {capacity.sku} · {capacity.region}
              </span>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}

/* --------------------------------- Estate --------------------------------- */

function EstateSection({ estate }: { estate: EstateSummary }) {
  const figures = [
    ...(estate.namingRuleConfirmed
      ? [
          {
            label: "Customers",
            value: estate.customers,
            note:
              estate.unassignedWorkspaces > 0
                ? `${estate.unassignedWorkspaces.toLocaleString("en")} workspaces not matched`
                : undefined,
          },
        ]
      : []),
    { label: "Workspaces", value: estate.workspaces },
    { label: "Reports", value: estate.reports, note: `${estate.paginatedReports.toLocaleString("en")} paginated` },
    { label: "Semantic models", value: estate.semanticModels },
    { label: "Connections", value: estate.connections, note: `on ${estate.gateways.toLocaleString("en")} ${estate.gateways === 1 ? "gateway" : "gateways"}` },
  ]

  return (
    <section aria-labelledby="estate" className="flex max-w-3xl flex-col gap-3">
      <div className="flex flex-wrap items-baseline justify-between gap-x-4 gap-y-1">
        <h2 id="estate" className="type-subtitle">
          Imported
        </h2>
        <span className="flex flex-wrap gap-x-5">
          {estate.namingRuleConfirmed ? (
            <Link to="/setup/customers" className="type-ui text-blue underline underline-offset-4 hover:text-blue-deep">
              Change the naming rule
            </Link>
          ) : null}
          <Link to="/setup/import" className="type-ui text-blue underline underline-offset-4 hover:text-blue-deep">
            Import again
          </Link>
        </span>
      </div>
      <dl className="grid grid-cols-1 gap-px overflow-hidden rounded-md border border-line bg-line sm:grid-cols-2">
        {figures.map((figure) => (
          <div key={figure.label} className="flex flex-col gap-1 bg-surface p-5 sm:last:odd:col-span-2">
            <dt className="type-caption text-ink-muted">{figure.label}</dt>
            <dd className="flex flex-wrap items-baseline gap-x-2">
              <span className="type-title" data-numeric>
                {figure.value.toLocaleString("en")}
              </span>
              {figure.note ? <span className="type-caption text-ink-muted">{figure.note}</span> : null}
            </dd>
          </div>
        ))}
      </dl>
      {estate.lastImportedAt ? (
        <p className="type-caption text-ink-muted">
          Last imported{" "}
          <time dateTime={estate.lastImportedAt}>
            {new Date(estate.lastImportedAt).toLocaleString("en", { dateStyle: "medium", timeStyle: "short" })}
          </time>
          .
        </p>
      ) : null}
    </section>
  )
}

/* --------------------------------- Screen --------------------------------- */

function System() {
  const state = useServerState()
  const installation = useQuery(installationQuery)
  const connection = useQuery(connectionQuery)
  const estate = useQuery(estateQuery)
  const { operator } = useRouteContext({ from: "/_app" })
  const checking = state.kind === "checking" || installation.isPending || connection.isPending || estate.isPending

  return (
    <div className="flex flex-col gap-10 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-col gap-1.5">
        <h1 className="type-title">System</h1>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          {connection.data
            ? estate.data?.lastImportedAt
              ? estate.data.namingRuleConfirmed
                ? estate.data.customers === 0
                  ? // Say what is true of an estate with nobody in it yet, and where it goes on from here.
                    estate.data.workspaces === 0
                    ? "This installation is connected and your naming rule is set. The capacities in scope hold no workspace yet. The Fleet page shows what makes your first customer."
                    : "This installation is connected and your naming rule is set. No workspace in scope follows it, so there is no customer yet. The Fleet page shows what makes your first one."
                  : "Your fleet is imported and your customers are confirmed. This page shows the installation itself: the server, the connection and what was imported."
                : estate.data.workspaces === 0
                  ? "This installation is connected, and the capacities in scope hold no workspace yet. Say how your workspaces should be named to start building your fleet."
                  : "Your fleet is imported. Review the customers PBI-Ops found in it to continue."
              : "This installation is connected. Your fleet appears here once the first import has run."
            : "This installation is new. Once Power BI is connected, your customers, their workspaces and their health appear here."}
        </p>
      </header>

      <section aria-labelledby="system" className="flex max-w-3xl flex-col gap-3">
        <h2 id="system" className="type-subtitle">
          System
        </h2>

        {state.kind === "unreachable" ? (
          <EmptyState icon={ServerOffIcon} tone="critical" title="Cannot reach the PBI-Ops server">
            The page loaded, but the server behind it did not answer. Start it with{" "}
            <code className="type-data">npm run dev:server</code>. This page checks again every 15 seconds.
          </EmptyState>
        ) : checking ? (
          <SkeletonRows names={["Server", "Database", "Setup", "Power BI"]} />
        ) : (
          <RuledRows rows={systemRows(state, installation.data, connection.data, estate.data)} />
        )}
      </section>

      {estate.data?.lastImportedAt ? <EstateSection estate={estate.data} /> : null}

      {connection.data ? (
        <ConnectionSection connection={connection.data} owner={operator.role === "Owner"} />
      ) : connection.data === null ? (
        <EmptyState
          icon={PlugIcon}
          title="No fleet connected"
          className="max-w-3xl"
          action={
            <Button asChild>
              <Link to="/setup/connect">Continue setup</Link>
            </Button>
          }
        >
          Connecting imports your workspaces, reports, semantic models and connections. Importing only reads. You
          can also explore a demo fleet first.
        </EmptyState>
      ) : null}
    </div>
  )
}
