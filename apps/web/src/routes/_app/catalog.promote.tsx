import type { Release } from "@pbi-ops/api-client"
import { Badge, Button, EmptyState, Input, Label, Skeleton } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link } from "@tanstack/react-router"
import { ArrowLeftIcon, CircleCheckIcon, SearchXIcon, ServerOffIcon } from "lucide-react"
import * as React from "react"
import { FormError } from "@/auth/form-error"
import { KIND } from "@/fleet/catalog"
import { when } from "@/fleet/health"
import { promoteReport, promotionQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/catalog/promote")({
  head: () => ({ meta: [{ title: "Make a report standard · PBI-Ops" }] }),
  validateSearch: (search: Record<string, unknown>): { report: string } => ({
    report: typeof search.report === "string" ? search.report : "",
  }),
  component: PromotePage,
})

function Frame({ back, children }: { back: React.ReactNode; children: React.ReactNode }) {
  return (
    <div className="flex flex-col gap-8 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      {back}
      {children}
    </div>
  )
}

function Done({ release, customer }: { release: Release; customer: string }) {
  return (
    <section aria-labelledby="done" className="flex max-w-3xl flex-col gap-4">
      <EmptyState icon={CircleCheckIcon} title={`${release.name} is standard now`}>
        Version {release.version} is in the catalog, made from {customer}'s report. Nothing was published: the customers
        get it through a rollout, which you read before it runs.
      </EmptyState>
      <p className="max-w-[62ch] type-ui text-ink-soft">
        {customer}'s own copy stays where it is. Once it has the standard one, its copy can be removed.
      </p>
      <div className="flex flex-wrap gap-2">
        <Button asChild>
          <Link to="/changes/rollout" search={{ release: release.id }}>
            Roll it out
          </Link>
        </Button>
        <Button asChild variant="outline">
          <Link to="/catalog/item" search={{ name: release.name, kind: release.kind }}>
            Open the catalog item
          </Link>
        </Button>
      </div>
    </section>
  )
}

function PromotePage() {
  const { report } = Route.useSearch()
  const [name, setName] = React.useState<string | null>(null)
  const [version, setVersion] = React.useState("")
  const [file, setFile] = React.useState<File | null>(null)
  const [problem, setProblem] = React.useState<string | null>(null)
  const [done, setDone] = React.useState<Release | null>(null)

  // The item it becomes follows the name as it is typed, so an existing item is recognised before anything is saved.
  const [asked, setAsked] = React.useState<string | undefined>(undefined)
  React.useEffect(() => {
    const timer = setTimeout(() => setAsked(name ?? undefined), 250)
    return () => clearTimeout(timer)
  }, [name])
  const view = useQuery({ ...promotionQuery(report, asked), placeholderData: (previous) => previous })

  const promote = useMutation({
    mutationFn: () => promoteReport(report, { name: name ?? view.data?.report ?? "", version, file }),
    onSuccess: (result) => {
      if ("problem" in result) setProblem(result.problem)
      else {
        setProblem(null)
        setDone(result.release)
      }
    },
    onError: (error) => setProblem(error.message),
  })

  const data = view.data
  const back = data ? (
    <Link
      to="/customers/$customerId"
      params={{ customerId: data.customer.id }}
      className="inline-flex items-center gap-1.5 self-start type-ui text-ink-soft hover:text-ink"
    >
      <ArrowLeftIcon aria-hidden className="size-4" />
      {data.customer.name}
    </Link>
  ) : (
    <Link to="/" className="inline-flex items-center gap-1.5 self-start type-ui text-ink-soft hover:text-ink">
      <ArrowLeftIcon aria-hidden className="size-4" />
      Fleet
    </Link>
  )

  if (view.isPending) {
    return (
      <Frame back={back}>
        <Skeleton className="h-72 w-full max-w-3xl" />
      </Frame>
    )
  }

  if (view.isError || !data) {
    return (
      <Frame back={back}>
        {view.isError ? (
          <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read this report" className="max-w-3xl">
            The server did not answer. Reload the page to try again.
          </EmptyState>
        ) : (
          <EmptyState icon={SearchXIcon} title="No such report" className="max-w-3xl">
            Only a report in one of a customer's workspaces can be made standard. Open the customer and choose it there.
          </EmptyState>
        )}
      </Frame>
    )
  }

  const item = data.item
  const typed = name ?? data.report

  return (
    <Frame back={back}>
      <header className="flex max-w-3xl flex-col gap-2">
        <h1 className="type-title">Make {data.report} standard</h1>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          {data.customer.name} built this report in {data.workspace}
          {data.modifiedAt ? `, last changed ${when(data.modifiedAt)}` : ""}. Made standard, it becomes a release in the
          catalog that every customer is expected to have. Nothing is published until you roll it out.
        </p>
        <div className="flex flex-wrap gap-2">
          <Badge variant="outline">{KIND[data.kind === "Paginated" ? "PaginatedReport" : "PowerBiReport"].one}</Badge>
          {data.environment ? <Badge variant="outline">{data.environment}</Badge> : null}
        </div>
      </header>

      {done ? (
        <Done release={done} customer={data.customer.name} />
      ) : (
        <form
          aria-label="Make the report standard"
          className="flex max-w-3xl flex-col gap-6"
          onSubmit={(event) => {
            event.preventDefault()
            setProblem(null)
            promote.mutate()
          }}
        >
          <div className="flex flex-col gap-2">
            <Label htmlFor="item-name">Name in the catalog</Label>
            <Input id="item-name" value={typed} maxLength={400} onChange={(event) => setName(event.target.value)} />
            <p className="type-caption text-ink-muted" aria-live="polite">
              {item.exists && !item.isStandard && item.releases === 0 && item.customers <= 1
                ? "A new standard item. Only this customer has it so far."
                : item.exists
                ? `The catalog has ${item.name} already${item.isStandard ? ", as a standard item" : ""}: this becomes its next release${item.customers > 0 ? `, and replaces the copy ${item.customers === 1 ? "1 customer has" : `${item.customers} customers have`} when rolled out` : ""}.`
                : "A new item in the catalog. No customer has it in its workspace yet."}
            </p>
          </div>

          <div className="flex flex-col gap-2">
            <Label htmlFor="item-version">Version</Label>
            <Input
              id="item-version"
              className="max-w-48"
              value={version}
              maxLength={50}
              placeholder={item.releases === 0 ? "1" : `${item.releases + 1}`}
              onChange={(event) => setVersion(event.target.value)}
            />
            <p className="type-caption text-ink-muted">Left empty, the next whole number is taken.</p>
          </div>

          <fieldset className="flex flex-col gap-2">
            <legend className="type-ui font-medium text-ink">The report's file</legend>
            {data.canFetch ? (
              <p className="max-w-[62ch] type-ui text-ink-soft">
                PBI-Ops fetches its definition from Power BI. A paginated report's definition holds no data, only how the
                report is laid out and what it asks its data source. To use another file, choose it here.
              </p>
            ) : (
              <p className="max-w-[62ch] type-ui text-ink-soft">
                A Power BI report's file can carry {data.customer.name}'s data, so PBI-Ops does not fetch it. Upload a copy
                of the .pbix without that data, for example one that reads through a connection or has its data removed.
              </p>
            )}
            <Label htmlFor="item-file" className="mt-1">
              {data.canFetch ? "Another file (optional)" : "File (.pbix)"}
            </Label>
            <Input
              id="item-file"
              type="file"
              accept={data.canFetch ? ".rdl" : ".pbix"}
              onChange={(event) => setFile(event.target.files?.[0] ?? null)}
            />
          </fieldset>

          {problem ? <FormError>{problem}</FormError> : null}

          <div className="flex flex-wrap items-center gap-3">
            <Button type="submit" disabled={promote.isPending || typed.trim() === "" || (!data.canFetch && !file)}>
              {promote.isPending ? (data.canFetch && !file ? "Fetching the file" : "Saving") : "Make it standard"}
            </Button>
            <p className="type-caption text-ink-muted">Nothing is published. You choose who gets it in the rollout that follows.</p>
          </div>
        </form>
      )}
    </Frame>
  )
}
