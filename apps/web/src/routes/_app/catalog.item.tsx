import type { CatalogKind } from "@pbi-ops/api-client"
import { Badge, EmptyState, Skeleton } from "@pbi-ops/ui"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import { ArrowLeftIcon, SearchXIcon, ServerOffIcon } from "lucide-react"
import { day, KIND, KINDS, spread } from "@/fleet/catalog"
import { Releases } from "@/fleet/releases"
import { catalogItemQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/catalog/item")({
  head: () => ({ meta: [{ title: "Catalog item · PBI-Ops" }] }),
  validateSearch: (search: Record<string, unknown>): { name: string; kind: CatalogKind } => ({
    name: typeof search.name === "string" ? search.name : "",
    kind: KINDS.find((x) => x === search.kind) ?? "PaginatedReport",
  }),
  component: CatalogItemPage,
})

function CatalogItemPage() {
  const { name, kind } = Route.useSearch()
  const detail = useQuery(catalogItemQuery(name, kind))

  const back = (
    <Link to="/catalog" className="inline-flex items-center gap-1.5 self-start type-ui text-ink-soft hover:text-ink">
      <ArrowLeftIcon aria-hidden className="size-4" />
      Catalog
    </Link>
  )

  if (detail.isPending || detail.isError || detail.data === null) {
    return (
      <div className="flex flex-col gap-6 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
        {back}
        {detail.isPending ? (
          <Skeleton className="h-64 w-full max-w-3xl" />
        ) : detail.isError ? (
          <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read this item" className="max-w-3xl">
            The server did not answer. Reload the page to try again.
          </EmptyState>
        ) : (
          <EmptyState icon={SearchXIcon} title="No such item" className="max-w-3xl">
            No customer has an item with this name, and no release of one is uploaded. Go back to the catalog to find
            it.
          </EmptyState>
        )}
      </div>
    )
  }

  const { item, missingFrom, days } = detail.data
  // Expected of some customers only: those given a pack that holds it.
  const inPack = !item.isStandard && (item.packs ?? []).length > 0

  return (
    <div className="flex flex-col gap-10 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-col gap-3">
        {back}
        <div className="flex flex-wrap items-center gap-3">
          <h1 className="type-title">{item.name}</h1>
          <Badge variant="outline">{KIND[item.kind].one}</Badge>
          {item.isStandard ? <Badge variant="teal">Standard</Badge> : item.uploadedOnly ? null : <Badge variant="secondary">Not standard</Badge>}
          {item.uploadedOnly ? <Badge variant="secondary">No customer has it yet</Badge> : null}
          {(item.packs ?? []).map((pack) => (
            <Badge key={pack} variant="outline">
              In {pack}
            </Badge>
          ))}
        </div>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          {/* Known through its uploaded releases alone, there is nothing to say about coverage. */}
          {item.uploadedOnly && item.isStandard ? (
            <>
              You ruled that every customer should have it, so each customer you onboard is given its newest release.
              Customers that exist already get it through a rollout. If its last release is deleted, it leaves the
              catalog.
            </>
          ) : item.uploadedOnly ? (
            <>
              It is in the catalog because a release of it was uploaded. Roll a release out to one customer to try it,
              or to every customer. To give it to every new customer, mark it standard in the catalog. If its last
              release is deleted before then, it leaves the catalog.
            </>
          ) : (
            <>
              {item.customers === 1 ? "1 customer has it." : `${item.customers.toLocaleString("en")} customers have it.`}{" "}
              {item.isStandard
                ? item.decided
                  ? "You ruled that every customer should."
                  : "That is at least half, so it is taken as standard."
                : item.decided
                  ? "You ruled that it is not part of the standard set."
                  : inPack
                    ? "It is in a pack, so it is expected only of the customers given that pack."
                    : "That is fewer than half, so it is not taken as standard."}
            </>
          )}
        </p>
      </header>

      <Releases name={item.name} kind={item.kind} />

      {/* For a report nobody has, the list would be every customer there is. */}
      <section aria-labelledby="missing" hidden={item.uploadedOnly && !inPack} className="flex max-w-3xl flex-col gap-3">
        <h2 id="missing" className="flex items-baseline gap-2 type-subtitle">
          {inPack ? "Customers given its pack, without it" : "Customers without it"}
          <span className="type-data text-ink-muted" data-numeric>
            {missingFrom.length.toLocaleString("en")}
          </span>
        </h2>
        {missingFrom.length === 0 ? (
          <p className="type-ui text-ink-soft">{inPack ? "Every customer given its pack has it." : "Every customer has it."}</p>
        ) : (
          <ul className="grid grid-cols-1 gap-x-8 border-y border-line py-2 sm:grid-cols-2 lg:grid-cols-3">
            {missingFrom.map((customer) => (
              <li key={`${customer.id}:${customer.environment ?? ""}`} className="py-1">
                <Link
                  to="/customers/$customerId"
                  params={{ customerId: customer.id }}
                  className="type-ui text-blue underline underline-offset-4 hover:text-blue-deep"
                >
                  {customer.name}
                </Link>
                {customer.environment ? <span className="type-caption text-ink-muted"> in {customer.environment}</span> : null}
              </li>
            ))}
          </ul>
        )}
      </section>

      {days.length > 0 ? (
        <section aria-labelledby="days" className="flex max-w-3xl flex-col gap-3">
          <h2 id="days" className="type-subtitle">
            When the copies were last changed
          </h2>
          <p className="max-w-[62ch] type-ui text-ink-soft">
            {spread(item)}. Copies changed on the same day are probably the same release. A date is a hint, not proof:
            PBI-Ops does not download reports to compare them.
          </p>
          <dl className="divide-y divide-line border-y border-line">
            {days.slice(0, 12).map((entry) => (
              <div key={entry.day} className="flex items-baseline justify-between gap-6 py-2">
                <dt className="type-ui text-ink">{day(entry.day)}</dt>
                <dd className="type-data text-ink-soft" data-numeric>
                  {entry.customers.toLocaleString("en")} {entry.customers === 1 ? "customer" : "customers"}
                </dd>
              </div>
            ))}
          </dl>
          {days.length > 12 ? (
            <p className="type-caption text-ink-muted">The 12 most common of {days.length.toLocaleString("en")} days.</p>
          ) : null}
        </section>
      ) : null}
    </div>
  )
}
