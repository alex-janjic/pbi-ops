import type { SyncRun } from "@pbi-ops/api-client"
import {
  Button,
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
import { DownloadIcon, ServerOffIcon } from "lucide-react"
import { importsQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/imports")({
  head: () => ({ meta: [{ title: "Imports · PBI-Ops" }] }),
  component: Imports,
})

const RUN_STATUS: Record<SyncRun["status"], { status: FleetStatus; label: string }> = {
  Running: { status: "running", label: "Importing" },
  Succeeded: { status: "succeeded", label: "Imported" },
  PartlySucceeded: { status: "warning", label: "Imported, with gaps" },
  Failed: { status: "failed", label: "Failed" },
}

const STEP_NAME: Record<string, string> = {
  inventory: "Inventory",
  lineage: "Lineage",
  access: "Access",
  connections: "Connections",
  refresh: "Refresh state",
  usage: "Usage",
  subscriptions: "Subscriptions",
}

function when(value: string) {
  return new Date(value).toLocaleString("en", { dateStyle: "medium", timeStyle: "short" })
}

function took(run: SyncRun) {
  if (!run.finishedAt) return "Still running"
  const seconds = Math.max(0, Math.round((new Date(run.finishedAt).getTime() - new Date(run.startedAt).getTime()) / 1000))
  return seconds < 60 ? `${seconds} s` : `${Math.floor(seconds / 60)} min ${seconds % 60} s`
}

function Imports() {
  const runs = useQuery({ ...importsQuery, refetchInterval: (query) => (query.state.data?.[0]?.status === "Running" ? 1000 : false) })

  return (
    <div className="flex flex-col gap-8 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-wrap items-end justify-between gap-4">
        <div className="flex flex-col gap-1.5">
          <h1 className="type-title">Imports</h1>
          <p className="max-w-[62ch] type-ui text-ink-soft">
            Each import reads the capacities in scope and updates what PBI-Ops knows. It only reads.
          </p>
        </div>
        <Button asChild>
          <Link to="/setup/import">Open the import</Link>
        </Button>
      </header>

      {runs.isPending ? (
        <Skeleton className="h-40 w-full max-w-5xl" />
      ) : runs.isError ? (
        <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read the imports" className="max-w-3xl">
          The server did not answer. Reload the page to try again.
        </EmptyState>
      ) : runs.data.length === 0 ? (
        <EmptyState icon={DownloadIcon} title="No imports yet" className="max-w-3xl">
          Connect Power BI, choose what to read, then run the first import. It appears here with what it found.
        </EmptyState>
      ) : (
        <div className="max-w-5xl overflow-x-auto rounded-md border border-line bg-surface">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Started</TableHead>
                <TableHead>Result</TableHead>
                <TableHead className="text-right">Workspaces</TableHead>
                <TableHead className="text-right">Reports</TableHead>
                <TableHead className="text-right">Models</TableHead>
                <TableHead className="text-right">Removed</TableHead>
                <TableHead className="text-right">Took</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {runs.data.map((run) => {
                const problems = run.steps.filter((step) => step.status !== "Succeeded")
                return (
                  <TableRow key={run.id}>
                    <TableCell className="whitespace-nowrap">
                      <time dateTime={run.startedAt}>{when(run.startedAt)}</time>
                    </TableCell>
                    <TableCell>
                      <div className="flex flex-col items-start gap-1.5">
                        <StatusBadge size="sm" {...RUN_STATUS[run.status]} />
                        {run.error ? <span className="max-w-[52ch] type-caption text-ink-muted">{run.error}</span> : null}
                        {problems.map((step) => (
                          <span key={step.name} className="max-w-[52ch] type-caption text-ink-muted">
                            {STEP_NAME[step.name] ?? step.name} {step.status === "Skipped" ? "was skipped" : "failed"}: {step.detail}
                          </span>
                        ))}
                      </div>
                    </TableCell>
                    <TableCell className="text-right type-data" data-numeric>{run.workspaces.toLocaleString("en")}</TableCell>
                    <TableCell className="text-right type-data" data-numeric>{run.reports.toLocaleString("en")}</TableCell>
                    <TableCell className="text-right type-data" data-numeric>{run.semanticModels.toLocaleString("en")}</TableCell>
                    <TableCell className="text-right type-data" data-numeric>{run.removed.toLocaleString("en")}</TableCell>
                    <TableCell className="text-right whitespace-nowrap type-data" data-numeric>{took(run)}</TableCell>
                  </TableRow>
                )
              })}
            </TableBody>
          </Table>
        </div>
      )}
    </div>
  )
}
