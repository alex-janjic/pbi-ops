import { Button } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { useRouteContext } from "@tanstack/react-router"
import { ArrowDownIcon, ArrowUpIcon } from "lucide-react"
import { environmentsQuery, setEnvironmentOrder } from "@/lib/api"

/**
 * The environments customers live in, in the order a release moves through them. Shown only where
 * there is more than one: with one, there is nothing to put in order and nothing to promote.
 */
export function EnvironmentsSection() {
  const { operator } = useRouteContext({ from: "/_app" })
  const canEdit = operator.role !== "Viewer"
  const view = useQuery(environmentsQuery)
  const save = useMutation({ mutationFn: (order: string[]) => setEnvironmentOrder(order) })

  const environments = view.data?.environments ?? []
  if (environments.length < 2) return null
  const names = environments.map((x) => x.name)

  const move = (index: number, by: number) => {
    const next = [...names]
    const [name] = next.splice(index, 1)
    next.splice(index + by, 0, name)
    save.mutate(next)
  }

  return (
    <section aria-labelledby="environments" className="flex max-w-3xl flex-col gap-3">
      <div className="flex flex-col gap-1">
        <h2 id="environments" className="type-subtitle">
          Environments
        </h2>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          Your naming rule names {environments.length} environments. A release goes to one of them at a time, in this
          order, first to last: it is rolled out in the first, looked at, and then promoted to the next.{" "}
          {view.data?.stated ? "You set this order." : "The order is read off their names; change it if it is wrong."}
        </p>
      </div>
      <ol className="divide-y divide-line border-y border-line">
        {environments.map((environment, index) => (
          <li key={environment.name} className="flex flex-wrap items-center justify-between gap-x-6 gap-y-1 py-2">
            <span className="flex min-w-0 items-baseline gap-3">
              <span className="type-data text-ink-muted" data-numeric>
                {index + 1}
              </span>
              <span className="type-ui font-medium wrap-anywhere text-ink">{environment.name}</span>
              <span className="type-caption text-ink-muted">
                {environment.customers.toLocaleString("en")} {environment.customers === 1 ? "customer" : "customers"}
              </span>
            </span>
            {canEdit ? (
              <span className="flex gap-1">
                <Button
                  type="button"
                  variant="ghost"
                  size="icon-sm"
                  disabled={index === 0 || save.isPending}
                  aria-label={`Move ${environment.name} earlier`}
                  onClick={() => move(index, -1)}
                >
                  <ArrowUpIcon aria-hidden />
                </Button>
                <Button
                  type="button"
                  variant="ghost"
                  size="icon-sm"
                  disabled={index === environments.length - 1 || save.isPending}
                  aria-label={`Move ${environment.name} later`}
                  onClick={() => move(index, 1)}
                >
                  <ArrowDownIcon aria-hidden />
                </Button>
              </span>
            ) : null}
          </li>
        ))}
      </ol>
      {save.isError ? (
        <p role="alert" className="type-caption text-critical-fg">
          {save.error.message}
        </p>
      ) : null}
    </section>
  )
}
