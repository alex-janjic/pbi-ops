import type { Binding } from "@pbi-ops/api-client"
import {
  Badge,
  EmptyState,
  Input,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, useNavigate } from "@tanstack/react-router"
import { CableIcon, SearchXIcon } from "lucide-react"
import { PlanButton } from "@/fleet/changes"
import { ConnectionTemplatesSection } from "@/fleet/connection-templates"
import { CellText, CustomerLink, Figures, PointsAt, Screen, Sheet } from "@/fleet/screen"
import { bindingQuery, fleetConnectionsQuery, setBinding } from "@/lib/api"

export const Route = createFileRoute("/_app/connections")({
  head: () => ({ meta: [{ title: "Connections · PBI-Ops" }] }),
  validateSearch: (search: Record<string, unknown>): { q?: string } => ({
    q: typeof search.q === "string" && search.q.trim() !== "" ? search.q : undefined,
  }),
  component: Connections,
})

const AUTO = "auto"

/** One kind of item and the connection it reads through: worked out, or ruled by the operator. */
function BindingSelect({
  id,
  label,
  choice,
  options,
  busy,
  onChange,
}: {
  id: string
  label: string
  choice: Binding["models"]
  options: Binding["options"]
  busy: boolean
  onChange: (pattern: string | null) => void
}) {
  return (
    <div className="flex min-w-0 flex-col gap-1.5">
      <label htmlFor={id} className="type-ui font-medium text-ink">
        {label}
      </label>
      <Select value={choice.decided && choice.pattern ? choice.pattern : AUTO} disabled={busy} onValueChange={(value) => onChange(value === AUTO ? null : value)}>
        <SelectTrigger id={id} className="w-full sm:w-80">
          <SelectValue />
        </SelectTrigger>
        <SelectContent>
          <SelectItem value={AUTO}>Work it out</SelectItem>
          {options.map((option) => (
            <SelectItem key={option.namePattern} value={option.namePattern}>
              {option.namePattern} ({option.type})
            </SelectItem>
          ))}
        </SelectContent>
      </Select>
      <p className="max-w-[44ch] type-caption text-ink-muted">
        {choice.decided
          ? "Your ruling."
          : choice.pattern
            ? `Worked out: ${choice.pattern}.`
            : "Could not be worked out: there is more than one candidate. Until you choose, plans leave these unpointed."}
      </p>
    </div>
  )
}

/** Which of a customer's connections its items read through. Plans that publish or rebind follow this. */
function BindingRule() {
  const view = useQuery(bindingQuery)
  const change = useMutation({ mutationFn: (next: { models: string | null; paginated: string | null }) => setBinding(next.models, next.paginated) })
  const data = view.data
  if (!data || data.options.length === 0) return null

  const ruled = { models: data.models.decided ? data.models.pattern : null, paginated: data.paginated.decided ? data.paginated.pattern : null }

  return (
    <section aria-labelledby="binding" className="flex max-w-3xl flex-col gap-4">
      <div className="flex flex-col gap-1">
        <h2 id="binding" className="type-subtitle">
          Which connection reports read through
        </h2>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          A customer has more than one connection. When a plan publishes a report or repairs a model, it points it at
          the connection of this kind. Semantic models are worked out from lineage. Power BI does not say which
          connection a paginated report uses, so with several candidates you choose. Choosing changes nothing in
          Power BI.
        </p>
      </div>
      <div className="flex flex-wrap gap-x-8 gap-y-5">
        <BindingSelect
          id="binding-models"
          label="Semantic models"
          choice={data.models}
          options={data.options}
          busy={change.isPending}
          onChange={(pattern) => change.mutate({ ...ruled, models: pattern })}
        />
        <BindingSelect
          id="binding-paginated"
          label="Paginated reports"
          choice={data.paginated}
          options={data.options}
          busy={change.isPending}
          onChange={(pattern) => change.mutate({ ...ruled, paginated: pattern })}
        />
      </div>
      {change.isError ? (
        <p role="alert" className="type-caption text-critical-fg">
          The server did not answer. The choice was not saved.
        </p>
      ) : null}
      <PlanButton
        request={{ kind: "Rebind", customerId: null }}
        hint="Writes a plan that points every semantic model reading from a source that is not its own customer's at that customer's connection."
      >
        Plan a rebind
      </PlanButton>
    </section>
  )
}

function Connections() {
  const { q } = Route.useSearch()
  const navigate = useNavigate({ from: "/connections" })
  const view = useQuery(fleetConnectionsQuery)
  const needle = (q ?? "").trim().toLowerCase()
  const shown = (view.data?.connections ?? []).filter(
    (x) => needle === "" || x.name.toLowerCase().includes(needle) || (x.customer?.name.toLowerCase().includes(needle) ?? false)
  )

  return (
    <Screen
      title="Connections"
      lead="Every gateway your in-scope models use, and the connections on them. PBI-Ops stores where a connection points and the kind of credential, never a secret."
      state={view.isPending ? "loading" : view.isError ? "error" : "ready"}
    >
      {view.data && view.data.connections.length === 0 && view.data.unseenDataSources === 0 ? (
        <>
          <EmptyState icon={CableIcon} title="No connections yet" className="max-w-3xl">
            Connections are read with every import, once a semantic model in scope reads through a gateway or a
            customer's connections were made from here.
          </EmptyState>
          <BindingRule />
          <ConnectionTemplatesSection />
        </>
      ) : view.data ? (
        <>
          <Figures
            figures={[
              { label: "Gateways", value: view.data.gateways.length },
              { label: "Connections", value: view.data.connections.length },
              { label: "Without a customer", value: view.data.unassigned, tone: "attention" },
              { label: "Customers without a connection", value: view.data.customersWithoutConnection.length, tone: "attention" },
            ]}
          />

          {view.data.unseenDataSources > 0 ? (
            <EmptyState icon={SearchXIcon} tone="attention" title="Some models read from a data source that is not listed here" className="max-w-3xl">
              {view.data.modelsOnUnseenDataSources.toLocaleString("en")} semantic{" "}
              {view.data.modelsOnUnseenDataSources === 1 ? "model reads" : "models read"} from{" "}
              {view.data.unseenDataSources.toLocaleString("en")} data{" "}
              {view.data.unseenDataSources === 1 ? "source" : "sources"} that this sign-in cannot see as a connection. The
              connection may have been deleted, or sit on a gateway this sign-in has no access to.
            </EmptyState>
          ) : null}

          {view.data.customersWithoutConnection.length > 0 ? (
            <section aria-labelledby="without" className="flex max-w-3xl flex-col gap-2">
              <h2 id="without" className="type-subtitle">
                Customers without a connection
              </h2>
              <ul className="grid grid-cols-1 gap-x-8 border-y border-line py-2 type-ui sm:grid-cols-2 lg:grid-cols-3">
                {view.data.customersWithoutConnection.map((customer) => (
                  <li key={customer.id} className="py-1">
                    <CustomerLink customer={customer} />
                  </li>
                ))}
              </ul>
            </section>
          ) : null}

          <BindingRule />

          <ConnectionTemplatesSection />

          <section aria-labelledby="gateways" className="flex flex-col gap-3">
            <h2 id="gateways" className="type-subtitle">
              Gateways
            </h2>
            <ul className="max-w-3xl divide-y divide-line border-y border-line">
              {view.data.gateways.map((gateway) => (
                <li key={gateway.id} className="flex flex-wrap items-baseline justify-between gap-x-6 py-2.5">
                  <span className="flex flex-wrap items-baseline gap-x-3">
                    <span className="type-data text-ink">{gateway.name}</span>
                    <span className="type-caption text-ink-muted">{gateway.type}</span>
                  </span>
                  <span className="type-data text-ink-soft" data-numeric>
                    {gateway.connections.toLocaleString("en")} connections
                  </span>
                </li>
              ))}
            </ul>
          </section>

          <section aria-labelledby="list" className="flex flex-col gap-3">
            <div className="flex max-w-6xl flex-wrap items-end justify-between gap-3">
              <h2 id="list" className="type-subtitle">
                Connections
              </h2>
              <Input
                type="search"
                aria-label="Search connections"
                placeholder="Search by connection or customer"
                defaultValue={q ?? ""}
                className="w-full sm:w-80"
                onChange={(event) => void navigate({ search: { q: event.target.value || undefined }, replace: true })}
              />
            </div>
            {shown.length === 0 ? (
              <EmptyState icon={SearchXIcon} title="No connection matches" className="max-w-3xl">
                Clear the search to see every connection.
              </EmptyState>
            ) : (
              <Sheet>
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Connection</TableHead>
                      <TableHead>Customer</TableHead>
                      <TableHead>Type</TableHead>
                      <TableHead>Points at</TableHead>
                      <TableHead>Credential</TableHead>
                      <TableHead className="text-right">Models</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {shown.slice(0, 300).map((connection) => (
                      <TableRow key={connection.id}>
                        <TableCell>
                          {/* The few very long names wrap instead of setting the width of the whole column. */}
                          <CellText className="max-w-[44ch] min-w-[20ch] type-data break-words text-ink">{connection.name}</CellText>
                        </TableCell>
                        <TableCell>
                          <div className="flex flex-col items-start gap-1">
                            <CustomerLink customer={connection.customer} />
                            {connection.matchedBy === "name" ? <Badge variant="outline">Matched by name</Badge> : null}
                          </div>
                        </TableCell>
                        <TableCell>{connection.type}</TableCell>
                        <TableCell><PointsAt value={connection.path} className="max-w-[40ch] min-w-[24ch]" /></TableCell>
                        <TableCell>{connection.credentialType ?? "Not known"}</TableCell>
                        <TableCell className="text-right type-data" data-numeric>{connection.usedByModels.toLocaleString("en")}</TableCell>
                      </TableRow>
                    ))}
                  </TableBody>
                </Table>
              </Sheet>
            )}
            <p className="type-caption text-ink-muted">
              Showing {Math.min(shown.length, 300).toLocaleString("en")} of {view.data.connections.length.toLocaleString("en")}.
              {shown.length > 300 ? " Search to narrow the list." : ""}
            </p>
          </section>
        </>
      ) : null}
    </Screen>
  )
}
