import type { SyncRun } from "@pbi-ops/api-client"
import { Button, EmptyState, type FleetCell, FleetGrid, type FleetStatus, StatusBadge } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, redirect } from "@tanstack/react-router"
import { SproutIcon } from "lucide-react"
import * as React from "react"
import { AuthFrame } from "@/auth/auth-frame"
import { FormError, SERVER_UNREACHABLE } from "@/auth/form-error"
import { api, connectionQuery, estateQuery, latestImportQuery, queryClient, sessionQuery, workspacesQuery } from "@/lib/api"

export const Route = createFileRoute("/setup/import")({
  head: () => ({ meta: [{ title: "Import · PBI-Ops" }] }),
  beforeLoad: async ({ context }) => {
    const session = await context.queryClient.ensureQueryData(sessionQuery)
    if (session.setupRequired) throw redirect({ to: "/setup" })
    if (!session.operator) throw redirect({ to: "/sign-in" })

    const connection = await context.queryClient.fetchQuery(connectionQuery)
    if (!connection) throw redirect({ to: "/setup/connect" })
    if (connection.scope.length === 0) throw redirect({ to: "/setup/scope" })
    return { connection }
  },
  component: Import,
})

function Figures({ run }: { run: SyncRun }) {
  const figures = [
    { label: "Workspaces", value: run.workspaces },
    { label: "Reports", value: run.reports },
    { label: "Semantic models", value: run.semanticModels },
  ]
  return (
    <dl className="flex flex-wrap gap-x-10 gap-y-3" aria-live="polite">
      {figures.map((figure) => (
        <div key={figure.label} className="flex flex-col">
          <dt className="type-caption text-ink-muted">{figure.label}</dt>
          <dd className="type-title" data-numeric>
            {figure.value.toLocaleString("en")}
          </dd>
        </div>
      ))}
    </dl>
  )
}

const STEP_COPY: Record<string, { name: string; unit: string }> = {
  inventory: { name: "Workspaces, reports and models", unit: "workspaces" },
  lineage: { name: "Which connection each model uses", unit: "links" },
  access: { name: "Who has access to each workspace", unit: "grants" },
  connections: { name: "Gateways and connections", unit: "connections" },
  refresh: { name: "Refresh state", unit: "models with a refresh on record" },
  usage: { name: "How often reports are opened", unit: "days of the activity log" },
  subscriptions: { name: "Subscriptions in Power BI", unit: "subscriptions" },
}

const STEP_STATUS: Record<SyncRun["steps"][number]["status"], { status: FleetStatus; label: string }> = {
  Succeeded: { status: "succeeded", label: "Done" },
  Failed: { status: "failed", label: "Failed" },
  Skipped: { status: "skipped", label: "Skipped" },
}

/** What each part of the import did. A part that failed says so, instead of looking like there was nothing. */
function Steps({ run }: { run: SyncRun }) {
  if (run.steps.length === 0) return null
  return (
    <ol aria-label="Import steps" className="divide-y divide-line border-y border-line">
      {run.steps.map((step) => {
        const copy = STEP_COPY[step.name] ?? { name: step.name, unit: "items" }
        return (
          <li key={step.name} className="flex flex-wrap items-center gap-x-4 gap-y-1 py-2.5">
            <StatusBadge size="sm" {...STEP_STATUS[step.status]} />
            <span className="type-ui text-ink">{copy.name}</span>
            <span className="type-ui text-ink-muted">
              {step.status === "Succeeded" ? `${step.count.toLocaleString("en")} ${copy.unit}` : step.detail}
            </span>
            {/* A part that worked may still have something to say: where access was read from, for one. */}
            {step.status === "Succeeded" && step.detail ? (
              <span className="basis-full type-caption text-ink-muted">{step.detail}</span>
            ) : null}
          </li>
        )
      })}
    </ol>
  )
}

function Import() {
  const { connection } = Route.useRouteContext()
  const latest = useQuery(latestImportQuery)
  const run = latest.data ?? null
  const running = run?.status === "Running"

  // The grid is asked for again while the import runs, so cells appear as workspaces are written.
  const workspaces = useQuery({ ...workspacesQuery, refetchInterval: running ? 1000 : false })
  const [failure, setFailure] = React.useState<string | null>(null)

  // When a run ends, read the final picture once more and let the overview know.
  const status = run?.status
  React.useEffect(() => {
    if (status && status !== "Running") {
      void queryClient.invalidateQueries({ queryKey: workspacesQuery.queryKey })
      void queryClient.invalidateQueries({ queryKey: estateQuery.queryKey })
    }
  }, [status])

  const start = useMutation({
    mutationFn: async () => {
      const result = await api.POST("/api/sync").catch(() => null)
      if (!result) throw new Error(SERVER_UNREACHABLE)
      const { data, error, response } = result
      if (data) return data
      if (response.status === 409) throw new Error("An import is already running.")
      const detail = error && typeof error === "object" && "detail" in error ? String(error.detail ?? "") : ""
      throw new Error(detail || `The server answered ${response.status}. Try again.`)
    },
    onMutate: () => setFailure(null),
    onError: (error) => setFailure(error.message),
    onSuccess: (started) => queryClient.setQueryData(latestImportQuery.queryKey, started),
  })

  const cells: FleetCell[] = (workspaces.data ?? []).map((workspace) => ({
    id: workspace.id,
    name: workspace.name,
    // The state of the import for this workspace, not of the workspace's health: that comes later.
    status: "succeeded",
    detail:
      workspace.reports === 0 && workspace.semanticModels === 0
        ? "Imported. Empty workspace."
        : `Imported: ${workspace.reports.toLocaleString("en")} reports, ${workspace.semanticModels.toLocaleString("en")} semantic models.`,
  }))

  const scopeNames = connection.scope.map((x) => x.name).join(", ")
  const done = run?.status === "Succeeded" || run?.status === "PartlySucceeded"
  // Nothing there is a fine place to start: the fleet is then built from here.
  const nothingFound = done && run.workspaces === 0

  return (
    <AuthFrame step="Import" wide>
      <div className="flex flex-col gap-6">
        <header className="flex flex-col gap-2">
          <h1 className="type-title">Import your fleet</h1>
          <p className="max-w-[58ch] type-ui text-ink-soft">
            PBI-Ops reads the workspaces, reports, semantic models, access, connections and refresh state of{" "}
            <span className="type-data text-ink">{scopeNames}</span> and stores them here. It only reads.
          </p>
        </header>

        {failure ? <FormError>{failure}</FormError> : null}
        {run?.status === "Failed" ? <FormError>{run.error ?? "The import failed."}</FormError> : null}

        {run ? (
          <div className="flex flex-col gap-4">
            <div className="flex flex-wrap items-center gap-3">
              {running ? (
                <StatusBadge status="running" label="Importing" />
              ) : run.status === "Succeeded" ? (
                <StatusBadge status="succeeded" label="Imported" />
              ) : run.status === "PartlySucceeded" ? (
                <StatusBadge status="warning" label="Imported, with gaps" />
              ) : (
                <StatusBadge status="failed" label="Import failed" />
              )}
              <p className="type-ui text-ink-muted">
                {running
                  ? "You can leave this page. The import keeps running."
                  : run.status === "PartlySucceeded"
                    ? "The inventory is in. One part below did not work; nothing it had stored before was changed."
                    : run.status === "Succeeded" && run.removed > 0
                      ? `${run.removed.toLocaleString("en")} items that were here before are gone and were marked removed.`
                      : null}
              </p>
            </div>
            <Figures run={run} />
            <Steps run={run} />
          </div>
        ) : null}

        {cells.length > 0 ? (
          <FleetGrid cells={cells} label="Imported workspaces, one cell each" unit="workspace" />
        ) : nothingFound ? (
          <EmptyState icon={SproutIcon} title="Nothing is there yet, and that is fine">
            {connection.scope.length === 1 ? "This capacity holds" : "These capacities hold"} no workspace. You can
            build the fleet from here: say how your workspaces should be named, add your standard reports, then
            onboard your first customer.
          </EmptyState>
        ) : null}

        <div className="flex flex-wrap items-center gap-3">
          {done ? (
            <>
              <Button asChild size="lg">
                <Link to="/setup/customers">{nothingFound ? "Name your workspaces" : "Review your customers"}</Link>
              </Button>
              <Button variant="outline" size="lg" onClick={() => start.mutate()} disabled={start.isPending}>
                Import again
              </Button>
            </>
          ) : (
            <Button size="lg" onClick={() => start.mutate()} disabled={running || start.isPending || latest.isPending}>
              {running ? "Importing" : run?.status === "Failed" ? "Try again" : "Start the import"}
            </Button>
          )}
        </div>
      </div>
    </AuthFrame>
  )
}
