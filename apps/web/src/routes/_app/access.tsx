import type { FleetAccess } from "@pbi-ops/api-client"
import { EmptyState, Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@pbi-ops/ui"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute } from "@tanstack/react-router"
import { CircleCheckIcon, KeyRoundIcon } from "lucide-react"
import { CustomerLink, Figures, Screen, Sheet } from "@/fleet/screen"
import { fleetAccessQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/access")({
  head: () => ({ meta: [{ title: "Access · PBI-Ops" }] }),
  component: Access,
})

const kind = (value: string) => (value === "App" ? "Application" : value)

function Grants({ grants }: { grants: FleetAccess["exceptions"][number]["extra"] }) {
  return grants.length === 0 ? null : (
    <ul className="flex flex-col gap-0.5">
      {grants.map((grant, i) => (
        <li key={`${grant.displayName}-${grant.role}-${i}`}>
          <span className="font-medium text-ink">{grant.displayName}</span>{" "}
          <span className="text-ink-muted">
            ({kind(grant.kind)}, {grant.role})
          </span>
        </li>
      ))}
    </ul>
  )
}

function Access() {
  const view = useQuery(fleetAccessQuery)

  return (
    <Screen
      title="Access"
      lead="Who has access to your customers' workspaces. PBI-Ops reads what most workspaces share and shows the ones that differ; nothing is declared up front."
      state={view.isPending ? "loading" : view.isError ? "error" : "ready"}
    >
      {view.data && view.data.workspaces === 0 ? (
        <EmptyState icon={KeyRoundIcon} title="No workspaces yet" className="max-w-3xl">
          Access is read with every import. It shows here once a capacity in scope holds a workspace.
        </EmptyState>
      ) : view.data ? (
        <>
          <Figures
            figures={[
              { label: "Workspaces", value: view.data.workspaces },
              { label: "Usual grants", value: view.data.usual.length },
              { label: "Workspaces that differ", value: view.data.exceptions.length, tone: "attention" },
            ]}
          />

          <section aria-labelledby="usual" className="flex flex-col gap-3">
            <h2 id="usual" className="type-subtitle">
              What most workspaces share
            </h2>
            {view.data.usual.length === 0 ? (
              <EmptyState icon={KeyRoundIcon} tone="attention" title="No grant is shared by most workspaces" className="max-w-3xl">
                Access differs from workspace to workspace, so there is no usual set to compare against.
              </EmptyState>
            ) : (
              <Sheet>
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Who</TableHead>
                      <TableHead>Kind</TableHead>
                      <TableHead>Role</TableHead>
                      <TableHead className="text-right">Workspaces</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {view.data.usual.map((grant) => (
                      <TableRow key={`${grant.displayName}-${grant.role}`}>
                        <TableCell className="font-medium text-ink">{grant.displayName}</TableCell>
                        <TableCell>{kind(grant.kind)}</TableCell>
                        <TableCell>{grant.role}</TableCell>
                        <TableCell className="text-right type-data" data-numeric>
                          {grant.workspaces.toLocaleString("en")} of {view.data.workspaces.toLocaleString("en")}
                        </TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </Sheet>
            )}
          </section>

          <section aria-labelledby="differ" className="flex flex-col gap-3">
            <h2 id="differ" className="type-subtitle">
              Workspaces that differ
            </h2>
            {view.data.exceptions.length === 0 ? (
              <EmptyState icon={CircleCheckIcon} title="Every workspace has the usual access" className="max-w-3xl">
                No workspace has an extra grant or lacks a usual one.
              </EmptyState>
            ) : (
              <Sheet>
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Workspace</TableHead>
                      <TableHead>Customer</TableHead>
                      <TableHead>Has in addition</TableHead>
                      <TableHead>Lacks</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {view.data.exceptions.map((exception) => (
                      <TableRow key={exception.workspaceId}>
                        <TableCell className="type-data text-ink">{exception.workspace}</TableCell>
                        <TableCell><CustomerLink customer={exception.customer} /></TableCell>
                        <TableCell className="whitespace-normal"><Grants grants={exception.extra} /></TableCell>
                        <TableCell className="whitespace-normal"><Grants grants={exception.missing} /></TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </Sheet>
            )}
          </section>
        </>
      ) : null}
    </Screen>
  )
}
