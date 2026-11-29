import type { CatalogItem, CatalogKind } from "@pbi-ops/api-client"
import {
  Button,
  cn,
  EmptyState,
  Progress,
  Skeleton,
  Switch,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import { LibraryIcon, ServerOffIcon } from "lucide-react"
import * as React from "react"
import { KIND, KINDS, spread } from "@/fleet/catalog"
import { PacksSection } from "@/fleet/packs"
import { NewReport } from "@/fleet/releases"
import { CellText } from "@/fleet/screen"
import { catalogQuery, decideCatalogItem } from "@/lib/api"

export const Route = createFileRoute("/_app/catalog/")({
  head: () => ({ meta: [{ title: "Catalog · PBI-Ops" }] }),
  validateSearch: (search: Record<string, unknown>): { kind?: CatalogKind } => ({
    kind: KINDS.find((x) => x === search.kind),
  }),
  component: CatalogScreen,
})

/** Whether anyone is expected to have it: every customer for a standard item, the customers given its pack otherwise. */
function expected(item: CatalogItem) {
  return item.isStandard || (item.packs ?? []).length > 0
}

function StandardSwitch({ item }: { item: CatalogItem }) {
  const decide = useMutation({ mutationFn: (isStandard: boolean | null) => decideCatalogItem(item.name, item.kind, isStandard) })

  return (
    <div className="flex flex-col items-start gap-1">
      <Switch
        checked={item.isStandard}
        disabled={decide.isPending}
        aria-label={`${item.name} is part of the standard set`}
        onCheckedChange={(on) => decide.mutate(on)}
      />
      {item.decided ? (
        <button
          type="button"
          className="type-caption text-blue underline underline-offset-4 hover:text-blue-deep"
          onClick={() => decide.mutate(null)}
        >
          Your decision. Undo
        </button>
      ) : item.uploadedOnly ? (
        // Nobody has it, so there is no coverage to work anything out from: it is standard only when someone says so.
        <span className="type-caption text-ink-muted">Uploaded, not standard</span>
      ) : (item.packs ?? []).length > 0 ? (
        // In a pack it is for the customers given the pack, however many customers have it.
        <span className="type-caption text-ink-muted">In a pack, so not standard</span>
      ) : (
        <span className="type-caption text-ink-muted">Worked out from coverage</span>
      )}
    </div>
  )
}

function CatalogScreen() {
  const { kind } = Route.useSearch()
  const catalog = useQuery(catalogQuery)
  const items = (catalog.data?.items ?? []).filter((x) => !kind || x.kind === kind)
  const [adding, setAdding] = React.useState(false)
  // With no customer to work the standard set out from, it is declared: a report is standard when someone says so.
  const noCustomers = catalog.data?.customers === 0

  return (
    <div className="flex flex-col gap-8 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-col gap-3">
        <div className="flex flex-col gap-1.5">
          <h1 className="type-title">Catalog</h1>
          <p className="max-w-[66ch] type-ui text-ink-soft">
            {noCustomers
              ? "The reports every customer should get. There is no customer yet to work that out from, so you say it: add a report, mark it standard, and every customer you onboard is given it."
              : "Your standard reports and models, worked out from what customers actually have. An item at least half of them have is taken as standard, so the customers that lack it stand out. You can overrule that for any item."}
          </p>
        </div>
        {/* A report nobody has yet cannot be worked out from customers: it is added here, by its file. */}
        {catalog.data ? (
          <Button
            type="button"
            variant="outline"
            className="self-start"
            aria-expanded={adding}
            aria-controls="new-report"
            onClick={() => setAdding((on) => !on)}
          >
            Add a report
          </Button>
        ) : null}
      </header>

      {adding && catalog.data ? <NewReport id="new-report" standardByDefault={noCustomers} /> : null}

      {/* A pack is made of catalog items, so there is nothing to offer before the catalog has any. */}
      {catalog.data && catalog.data.items.length > 0 ? <PacksSection /> : null}

      {catalog.isPending ? (
        <Skeleton className="h-64 w-full max-w-6xl" />
      ) : catalog.isError ? (
        <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read the catalog" className="max-w-3xl">
          The server did not answer. Reload the page to try again.
        </EmptyState>
      ) : catalog.data.items.length === 0 ? (
        noCustomers ? (
          <EmptyState
            icon={LibraryIcon}
            title="No reports yet"
            className="max-w-3xl"
            action={
              adding ? null : (
                <Button type="button" onClick={() => setAdding(true)}>
                  Add your first report
                </Button>
              )
            }
          >
            Add the reports every customer should get, as .rdl or .pbix files. Adding one publishes nothing. A report
            you mark standard is given to every customer you onboard.
          </EmptyState>
        ) : (
          <EmptyState icon={LibraryIcon} title="No catalog yet" className="max-w-3xl">
            Your customers' workspaces hold no report or model yet. Add a report above to start a standard set,
            or import again once the workspaces are filled.
          </EmptyState>
        )
      ) : (
        <section aria-labelledby="items" className="flex max-w-6xl flex-col gap-3">
          <h2 id="items" className="type-subtitle">
            {catalog.data.populatedCustomers === 0
              ? `${catalog.data.standardItems.toLocaleString("en")} standard ${catalog.data.standardItems === 1 ? "item" : "items"}. No customer has anything yet`
              : `${catalog.data.standardItems.toLocaleString("en")} standard items across ${catalog.data.populatedCustomers.toLocaleString("en")} customers`}
          </h2>

          <nav aria-label="Filter by kind">
            <ul className="flex w-fit flex-wrap border border-line-strong p-0.5">
              {[undefined, ...KINDS].map((option) => {
                const on = option === kind
                const count = option ? catalog.data.items.filter((x) => x.kind === option).length : catalog.data.items.length
                return (
                  <li key={option ?? "all"}>
                    <Link
                      to="/catalog"
                      search={option ? { kind: option } : {}}
                      aria-current={on ? "true" : undefined}
                      className={cn(
                        "flex h-8 items-center gap-2 px-3 type-ui transition-colors duration-(--dur-fast) ease-out",
                        on ? "bg-ink font-medium text-ink-inverse" : "text-ink-soft hover:bg-mist hover:text-ink"
                      )}
                    >
                      {option ? KIND[option].many : "All"}
                      <span className={cn("type-data", on ? "text-ink-inverse" : "text-ink-muted")} data-numeric>
                        {count.toLocaleString("en")}
                      </span>
                    </Link>
                  </li>
                )
              })}
            </ul>
          </nav>

          <div className="overflow-x-auto rounded-md border border-line bg-surface">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Item</TableHead>
                  <TableHead>Customers that have it</TableHead>
                  <TableHead className="text-right">Missing</TableHead>
                  <TableHead>Last changed</TableHead>
                  <TableHead>Standard</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {items.map((item) => (
                  <TableRow key={`${item.kind}:${item.name}`}>
                    <TableCell>
                      <div className="flex flex-col">
                        <Link
                          to="/catalog/item"
                          search={{ name: item.name, kind: item.kind }}
                          className="font-medium text-ink underline-offset-4 hover:underline"
                        >
                          {item.name}
                        </Link>
                        <span className="type-caption text-ink-muted">
                          {KIND[item.kind].one}
                          {(item.packs ?? []).length > 0 ? `, in ${(item.packs ?? []).join(", ")}` : ""}
                        </span>
                      </div>
                    </TableCell>
                    <TableCell>
                      {item.uploadedOnly ? (
                        // Known through an uploaded release alone: there is no coverage to draw.
                        <span className="whitespace-nowrap type-ui text-ink-soft">No customer has it yet</span>
                      ) : (
                        <div className="flex min-w-40 items-center gap-3">
                          <Progress value={item.coverage * 100} aria-label={`${Math.round(item.coverage * 100)} percent of customers`} className="w-24" />
                          <span className="whitespace-nowrap type-data text-ink-soft" data-numeric>
                            {item.customers.toLocaleString("en")} of {catalog.data.populatedCustomers.toLocaleString("en")}
                          </span>
                        </div>
                      )}
                    </TableCell>
                    <TableCell
                      className={cn("text-right type-data", expected(item) && item.missing > 0 ? "font-semibold text-attention-fg" : "text-ink-muted")}
                      data-numeric
                    >
                      {expected(item) ? item.missing.toLocaleString("en") : ""}
                    </TableCell>
                    <TableCell>
                      <CellText className="max-w-[40ch] min-w-[20ch] type-ui text-ink-soft">{spread(item) ?? ""}</CellText>
                    </TableCell>
                    <TableCell>
                      <StandardSwitch item={item} />
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </div>
        </section>
      )}
    </div>
  )
}
