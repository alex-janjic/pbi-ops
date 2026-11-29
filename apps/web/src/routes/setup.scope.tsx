import { Button, Checkbox, EmptyState, Skeleton } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, redirect, useRouter } from "@tanstack/react-router"
import { ServerOffIcon } from "lucide-react"
import * as React from "react"
import { AuthFrame } from "@/auth/auth-frame"
import { FormError, SERVER_UNREACHABLE } from "@/auth/form-error"
import { ModeChoice, saveMode } from "@/fleet/connection"
import { api, capacitiesQuery, connectionQuery, queryClient, sessionQuery } from "@/lib/api"

export const Route = createFileRoute("/setup/scope")({
  head: () => ({ meta: [{ title: "Scope · PBI-Ops" }] }),
  beforeLoad: async ({ context }) => {
    const session = await context.queryClient.ensureQueryData(sessionQuery)
    if (session.setupRequired) throw redirect({ to: "/setup" })
    if (!session.operator) throw redirect({ to: "/sign-in" })

    // There is nothing to scope until something is connected.
    const connection = await context.queryClient.fetchQuery(connectionQuery)
    if (!connection) throw redirect({ to: "/setup/connect" })
    return { connection }
  },
  component: Scope,
})

function Scope() {
  const router = useRouter()
  const { connection } = Route.useRouteContext()
  const capacities = useQuery(capacitiesQuery)
  const [failure, setFailure] = React.useState<string | null>(null)

  // Nothing is preselected on a first visit. On a later visit the current scope is shown, to be changed.
  const [chosen, setChosen] = React.useState<ReadonlySet<string>>(() => new Set(connection.scope.map((x) => x.id)))

  // What PBI-Ops may do there. The demo fleet has no such choice: it lives on this machine.
  const real = connection.kind !== "Simulator"
  const [mode, setMode] = React.useState(connection.mode)

  const toggle = (id: string, on: boolean) =>
    setChosen((current) => {
      const next = new Set(current)
      if (on) next.add(id)
      else next.delete(id)
      return next
    })

  const save = useMutation({
    mutationFn: async () => {
      const result = await api.PUT("/api/connection/scope", { body: { capacityIds: [...chosen] } }).catch(() => null)
      if (!result) throw new Error(SERVER_UNREACHABLE)
      const { data, error, response } = result
      if (data) return real && mode !== data.mode ? saveMode(mode) : data
      const detail = error && typeof error === "object" && "detail" in error ? String(error.detail ?? "") : ""
      if (response.status === 400) throw new Error("One of those capacities is no longer visible. Reload the page and choose again.")
      throw new Error(detail || `The server answered ${response.status}. Try again.`)
    },
    onMutate: () => setFailure(null),
    onError: (error) => setFailure(error.message),
    onSuccess: async (updated) => {
      queryClient.setQueryData(connectionQuery.queryKey, updated)
      await queryClient.invalidateQueries({ queryKey: capacitiesQuery.queryKey })
      await router.navigate({ to: "/setup/import" })
    },
  })

  const count = chosen.size

  return (
    <AuthFrame step="Scope" wide>
      <form
        className="flex flex-col gap-6"
        onSubmit={(event) => {
          event.preventDefault()
          if (count > 0) save.mutate()
        }}
      >
        <header className="flex flex-col gap-2">
          <h1 className="type-title">Choose what to read</h1>
          <p className="max-w-[58ch] type-ui text-ink-soft">
            PBI-Ops reads only the capacities you select. The others are never read and nothing about them is
            stored.
          </p>
        </header>

        {failure ? <FormError>{failure}</FormError> : null}

        {capacities.isPending ? (
          <Skeleton className="h-36 w-full" />
        ) : capacities.isError ? (
          <EmptyState
            icon={ServerOffIcon}
            tone="critical"
            title="Could not read the capacities"
            action={
              <Button type="button" variant="outline" onClick={() => void capacities.refetch()}>
                Try again
              </Button>
            }
          >
            The connection did not answer. Nothing was changed.
          </EmptyState>
        ) : capacities.data.length === 0 ? (
          <EmptyState icon={ServerOffIcon} title="This connection sees no capacities">
            The identity it uses has no access to a capacity. Give it access in Power BI, then reload this page.
          </EmptyState>
        ) : (
          <fieldset>
            <legend className="sr-only">Capacities</legend>
            <ul className="divide-y divide-line border-y border-line">
              {capacities.data.map((capacity) => {
                const id = `capacity-${capacity.id}`
                return (
                  <li key={capacity.id}>
                    <label
                      htmlFor={id}
                      className="flex min-h-14 cursor-pointer items-center gap-3 py-3 transition-colors duration-(--dur-instant) hover:bg-mist-soft"
                    >
                      <Checkbox
                        id={id}
                        checked={chosen.has(capacity.id)}
                        onCheckedChange={(on) => toggle(capacity.id, on === true)}
                        className="ml-1"
                      />
                      <span className="flex min-w-0 flex-1 flex-wrap items-baseline gap-x-3 gap-y-0.5">
                        <span className="type-data text-ink">{capacity.name}</span>
                        <span className="type-caption text-ink-muted">
                          {capacity.sku} · {capacity.region}
                          {capacity.state === "Active" ? "" : ` · ${capacity.state}`}
                        </span>
                      </span>
                      {capacity.workspaceCount === null || capacity.workspaceCount === undefined ? null : (
                        <span className="pr-1 type-data text-ink-soft" data-numeric>
                          {capacity.workspaceCount.toLocaleString("en")} workspaces
                        </span>
                      )}
                    </label>
                  </li>
                )
              })}
            </ul>
          </fieldset>
        )}

        {real ? (
          <fieldset className="flex flex-col gap-3">
            <legend className="type-subtitle">What PBI-Ops may do there</legend>
            <p className="max-w-[58ch] pt-2 type-ui text-ink-soft">
              Importing only reads, whatever you choose here. An owner can change this later on the System page.
            </p>
            <ModeChoice value={mode} onChange={setMode} disabled={save.isPending} />
            {connection.serverLimit ? <p className="max-w-[58ch] type-caption text-ink-muted">{connection.serverLimit}</p> : null}
          </fieldset>
        ) : null}

        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <Button type="submit" size="lg" disabled={count === 0 || save.isPending || !capacities.data}>
            {save.isPending ? "Saving the scope" : count === 0 ? "Select a capacity" : count === 1 ? "Read 1 capacity" : `Read ${count} capacities`}
          </Button>
          <p className="type-caption text-ink-muted" aria-live="polite">
            {count === 0 ? "Nothing is selected." : "You can change this later."}
          </p>
        </div>
      </form>
    </AuthFrame>
  )
}
