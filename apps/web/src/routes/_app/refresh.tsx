import type { FleetRefresh } from "@pbi-ops/api-client"
import {
  Button,
  EmptyState,
  type FleetStatus,
  Input,
  Label,
  StatusBadge,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute } from "@tanstack/react-router"
import { CircleCheckIcon, CircleHelpIcon, ExternalLinkIcon, RefreshCwIcon } from "lucide-react"
import * as React from "react"
import { FormError } from "@/auth/form-error"
import { age, asOf, FreshnessText, percent, promise } from "@/fleet/freshness"
import { when } from "@/fleet/health"
import { CustomerLink, Figures, Screen, Sheet } from "@/fleet/screen"
import { fleetRefreshQuery, saveFreshnessPromise, saveModelPromise } from "@/lib/api"

export const Route = createFileRoute("/_app/refresh")({
  head: () => ({ meta: [{ title: "Refresh · PBI-Ops" }] }),
  component: Refresh,
})

const ISSUE: Record<string, { status: FleetStatus; label: string }> = {
  failed: { status: "failed", label: "Refresh failed" },
  "schedule-off": { status: "warning", label: "Schedule switched off" },
}

/** Customers listed before "Show all": the ones that need a look come first. */
const FIRST = 12

/** An owner changes how old data may be. Everyone else reads it. */
function PromiseSetting({ hours, owner }: { hours: number; owner: boolean }) {
  const [value, setValue] = React.useState(String(hours))
  const [editing, setEditing] = React.useState(false)
  const save = useMutation({ mutationFn: () => saveFreshnessPromise(Number(value)), onSuccess: () => setEditing(false) })

  if (!editing) {
    return (
      <div className="flex flex-wrap items-baseline gap-x-3 gap-y-1">
        <p className="type-ui text-ink-soft">
          The promise: a customer's data is no more than <span className="font-medium text-ink">{promise(hours)}</span> old.
        </p>
        {owner ? (
          <Button
            variant="outline"
            size="xs"
            onClick={() => {
              setValue(String(hours))
              setEditing(true)
            }}
          >
            Change
          </Button>
        ) : null}
      </div>
    )
  }

  return (
    <form
      noValidate
      className="flex flex-col gap-2"
      onSubmit={(event) => {
        event.preventDefault()
        save.mutate()
      }}
    >
      <Label htmlFor="promise-hours">How old may a customer's data be, in hours?</Label>
      <div className="flex flex-wrap items-center gap-2">
        <Input
          id="promise-hours"
          type="number"
          inputMode="numeric"
          min={1}
          max={720}
          className="w-28"
          value={value}
          onChange={(event) => setValue(event.target.value)}
        />
        <Button type="submit" variant="outline" disabled={save.isPending}>
          {save.isPending ? "Saving" : "Save"}
        </Button>
        <Button type="button" variant="ghost" onClick={() => setEditing(false)}>
          Cancel
        </Button>
      </div>
      <p className="type-caption text-ink-muted">From 1 to 720 hours. Whether it was kept is worked out again against the new number.</p>
      {save.isError ? <FormError>{save.error.message}</FormError> : null}
    </form>
  )
}

function Freshness({ freshness, owner }: { freshness: NonNullable<FleetRefresh["freshness"]>; owner: boolean }) {
  const [all, setAll] = React.useState(false)
  const shown = all ? freshness.customers : freshness.customers.slice(0, FIRST)
  const counted = freshness.fresh + freshness.stale + freshness.unknown

  return (
    <section aria-labelledby="freshness" className="flex flex-col gap-4">
      <div className="flex max-w-3xl flex-col gap-1.5">
        <h2 id="freshness" className="type-subtitle">
          How fresh each customer's data is
        </h2>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          A customer's data is as old as the last successful refresh of its stalest semantic model, in the environment its
          own users work in. Models that read live do not count.
        </p>
        <PromiseSetting hours={freshness.promiseHours} owner={owner} />
      </div>

      {counted === 0 ? (
        <EmptyState icon={RefreshCwIcon} title="No customer has data that refreshes" className="max-w-3xl">
          Every customer's semantic models read live, or none has a refresh on record, so there is no age to promise.
        </EmptyState>
      ) : (
        <>
          <dl className="flex flex-wrap gap-x-10 gap-y-3">
            <div className="flex flex-col">
              <dt className="type-caption text-ink-muted">Kept in the last 30 days</dt>
              <dd className="type-title" data-numeric>
                {freshness.kept == null ? "Not yet" : percent(freshness.kept)}
              </dd>
              <dd className="type-caption text-ink-muted">
                {freshness.looks === 0 ? "Counted from the next import on" : `of ${freshness.looks.toLocaleString("en")} looks by imports`}
              </dd>
            </div>
            <div className="flex flex-col">
              <dt className="type-caption text-ink-muted">Within the promise now</dt>
              <dd className="type-title" data-numeric>
                {freshness.fresh.toLocaleString("en")}
              </dd>
            </div>
            <div className="flex flex-col">
              <dt className="type-caption text-ink-muted">Older than promised</dt>
              <dd className={freshness.stale > 0 ? "type-title text-attention-fg" : "type-title"} data-numeric>
                {freshness.stale.toLocaleString("en")}
              </dd>
            </div>
            {freshness.unknown > 0 ? (
              <div className="flex flex-col">
                <dt className="type-caption text-ink-muted">Not known yet</dt>
                <dd className="type-title" data-numeric>
                  {freshness.unknown.toLocaleString("en")}
                </dd>
              </div>
            ) : null}
          </dl>

          <Sheet>
            <Table aria-label="Customers by how old their data is">
              <TableHeader>
                <TableRow>
                  <TableHead>Customer</TableHead>
                  <TableHead>Data age</TableHead>
                  <TableHead>Held back by</TableHead>
                  <TableHead className="text-right">Kept, 30 days</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {shown.map((row) => (
                  <TableRow key={row.customer.id}>
                    <TableCell className="font-medium">
                      <CustomerLink customer={row.customer} />
                    </TableCell>
                    <TableCell className="whitespace-nowrap">
                      <FreshnessText freshness={row.freshness} />
                      {row.freshness.dataAsOf ? (
                        <span className="block type-caption text-ink-muted">as of {asOf(row.freshness.dataAsOf)}</span>
                      ) : null}
                    </TableCell>
                    <TableCell className="text-ink-soft">
                      {row.freshness.oldest}
                      {row.freshness.promiseHours != null && row.freshness.promiseHours !== freshness.promiseHours ? (
                        <span className="block type-caption text-ink-muted">{promise(row.freshness.promiseHours)} promised for it</span>
                      ) : null}
                    </TableCell>
                    <TableCell className="text-right type-data" data-numeric>
                      {row.kept == null ? <span className="text-ink-muted">Not yet</span> : percent(row.kept)}
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </Sheet>
          {!all && freshness.customers.length > FIRST ? (
            <Button variant="outline" size="sm" className="self-start" onClick={() => setAll(true)}>
              Show all {freshness.customers.length.toLocaleString("en")}
            </Button>
          ) : null}
        </>
      )}

      {(freshness.models ?? []).length > 0 ? <ModelPromises freshness={freshness} owner={owner} /> : null}
    </section>
  )
}

type ModelRow = NonNullable<NonNullable<FleetRefresh["freshness"]>["models"]>[number]

/** What a model is held to, in words. */
function heldTo(model: ModelRow, fleet: number) {
  if (!model.counted) return "Not counted"
  return model.hours != null ? `${promise(model.hours)}, its own` : `${promise(fleet)}, the fleet's`
}

/** An owner changes what one model is held to: the fleet's promise, its own, or nothing. */
function ModelEditor({ model, fleet, onDone }: { model: ModelRow; fleet: number; onDone: () => void }) {
  const [choice, setChoice] = React.useState<"fleet" | "own" | "none">(!model.counted ? "none" : model.hours != null ? "own" : "fleet")
  const [hours, setHours] = React.useState(String(model.hours ?? fleet))
  const save = useMutation({
    mutationFn: () => saveModelPromise(model.name, choice === "own" ? Number(hours) : null, choice !== "none"),
    onSuccess: onDone,
  })
  const name = `promise-${model.name}`

  return (
    <form
      noValidate
      aria-label={`What ${model.name} is held to`}
      className="flex flex-col gap-2 py-1"
      onSubmit={(event) => {
        event.preventDefault()
        save.mutate()
      }}
    >
      <label className="flex items-center gap-2 type-ui">
        <input type="radio" name={name} checked={choice === "fleet"} onChange={() => setChoice("fleet")} />
        The fleet's promise, {promise(fleet)}
      </label>
      <div className="flex flex-wrap items-center gap-2">
        <label className="flex items-center gap-2 type-ui">
          <input type="radio" name={name} checked={choice === "own"} onChange={() => setChoice("own")} />
          Its own:
        </label>
        <Input
          aria-label={`Hours promised for ${model.name}`}
          type="number"
          inputMode="numeric"
          min={1}
          max={720}
          className="w-24"
          value={hours}
          onFocus={() => setChoice("own")}
          onChange={(event) => setHours(event.target.value)}
        />
        <span className="type-ui text-ink-soft">hours</span>
      </div>
      <label className="flex items-center gap-2 type-ui">
        <input type="radio" name={name} checked={choice === "none"} onChange={() => setChoice("none")} />
        Not counted: its data may be any age
      </label>
      {save.isError ? <FormError>{save.error.message}</FormError> : null}
      <div className="flex gap-2">
        <Button type="submit" size="sm" variant="outline" disabled={save.isPending}>
          {save.isPending ? "Saving" : "Save"}
        </Button>
        <Button type="button" size="sm" variant="ghost" onClick={onDone}>
          Cancel
        </Button>
      </div>
    </form>
  )
}

function ModelPromises({ freshness, owner }: { freshness: NonNullable<FleetRefresh["freshness"]>; owner: boolean }) {
  const [editing, setEditing] = React.useState<string | null>(null)
  const models = freshness.models ?? []

  return (
    <div className="flex flex-col gap-3">
      <div className="flex max-w-3xl flex-col gap-1">
        <h3 className="type-ui font-semibold">What each model is held to</h3>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          A model that refreshes once a month can have its own promise, and one whose data never changes can be left out.
          It applies to the model by its name, for every customer that has it.
        </p>
      </div>
      <Sheet>
        <Table aria-label="Semantic models by what they are held to">
          <TableHeader>
            <TableRow>
              <TableHead>Model</TableHead>
              <TableHead className="text-right">Customers</TableHead>
              <TableHead>Typical age</TableHead>
              <TableHead>Held to</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {models.map((model) => (
              <TableRow key={model.name}>
                <TableCell className="font-medium text-ink">{model.name}</TableCell>
                <TableCell className="text-right type-data" data-numeric>
                  {model.customers.toLocaleString("en")}
                </TableCell>
                <TableCell className="whitespace-nowrap text-ink-soft">
                  {model.medianAgeHours == null ? "Not known yet" : `${age(model.medianAgeHours)} old`}
                </TableCell>
                <TableCell>
                  {editing === model.name ? (
                    <ModelEditor model={model} fleet={freshness.promiseHours} onDone={() => setEditing(null)} />
                  ) : (
                    <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
                      <span className={model.counted ? "text-ink" : "text-ink-muted"}>{heldTo(model, freshness.promiseHours)}</span>
                      {owner ? (
                        <Button variant="outline" size="xs" aria-label={`Change what ${model.name} is held to`} onClick={() => setEditing(model.name)}>
                          Change
                        </Button>
                      ) : null}
                    </div>
                  )}
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      </Sheet>
    </div>
  )
}

function Refresh() {
  const view = useQuery(fleetRefreshQuery)
  const { operator } = Route.useRouteContext()

  return (
    <Screen
      title="Refresh"
      lead="How fresh each customer's data is against the promise, and the last refresh of every semantic model that has one, as of the last import. Power BI keeps a refresh record only for models that have refreshed or have a schedule; the rest are counted and left alone."
      state={view.isPending ? "loading" : view.isError ? "error" : "ready"}
    >
      {view.data && view.data.models === 0 ? (
        <EmptyState icon={RefreshCwIcon} title="No semantic models yet" className="max-w-3xl">
          Refresh state is read with every import. It shows here once a workspace in scope holds a semantic model.
        </EmptyState>
      ) : view.data ? (
        <>
          {view.data.refreshWasRead ? null : (
            <EmptyState icon={CircleHelpIcon} tone="attention" title="Refresh state could not be read by the last import" className="max-w-3xl">
              The numbers below are from an earlier import, or missing. Check the Imports page for why the refresh step
              failed, then import again.
            </EmptyState>
          )}

          {view.data.freshness ? <Freshness freshness={view.data.freshness} owner={operator.role === "Owner"} /> : null}

          <h2 className="type-subtitle">Last refresh of each model</h2>
          <Figures
            figures={[
              { label: "Completed", value: view.data.completed },
              { label: "Failed", value: view.data.failed, tone: "critical" },
              { label: "Schedule switched off", value: view.data.scheduleOff, tone: "attention" },
              ...(view.data.other > 0 ? [{ label: "Ended another way", value: view.data.other, tone: "attention" as const }] : []),
              { label: "No refresh on record", value: view.data.noRecord },
            ]}
          />

          <section aria-labelledby="issues" className="flex flex-col gap-3">
            <h2 id="issues" className="type-subtitle">
              Models that need a look
            </h2>
            {view.data.issues.length === 0 ? (
              <EmptyState icon={CircleCheckIcon} title="Nothing needs a look" className="max-w-3xl">
                No last refresh failed, and no refresh schedule is switched off.
              </EmptyState>
            ) : (
              <Sheet>
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Model</TableHead>
                      <TableHead>What</TableHead>
                      <TableHead>Customer</TableHead>
                      <TableHead>Last refresh</TableHead>
                      <TableHead>Power BI</TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {view.data.issues.map((issue) => (
                      <TableRow key={`${issue.modelId}:${issue.issue}`}>
                        <TableCell>
                          <div className="flex flex-col">
                            <span className="font-medium text-ink">{issue.model}</span>
                            <span className="type-caption text-ink-muted">{issue.workspace}</span>
                          </div>
                        </TableCell>
                        <TableCell>
                          <StatusBadge size="sm" {...(ISSUE[issue.issue] ?? { status: "unknown", label: issue.issue })} />
                        </TableCell>
                        <TableCell><CustomerLink customer={issue.customer} /></TableCell>
                        <TableCell className="whitespace-nowrap text-ink-soft">{when(issue.lastRefreshAt)}</TableCell>
                        <TableCell>
                          <a
                            href={issue.portalUrl}
                            target="_blank"
                            rel="noreferrer"
                            aria-label={`Open ${issue.model} in Power BI (new tab)`}
                            className="inline-flex items-center gap-1 whitespace-nowrap text-blue underline underline-offset-4 hover:text-blue-deep"
                          >
                            Open
                            <ExternalLinkIcon aria-hidden className="size-3.5" />
                          </a>
                        </TableCell>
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
