import type { ReleaseDetail } from "@pbi-ops/api-client"
import {
  Badge,
  Button,
  EmptyState,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
  Skeleton,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router"
import { ArrowLeftIcon, SearchXIcon, ServerOffIcon } from "lucide-react"
import type * as React from "react"
import { KIND } from "@/fleet/catalog"
import { when } from "@/fleet/health"
import { ChangesList, ChecksList, checksSummary } from "@/fleet/release-review"
import { bytes } from "@/fleet/releases"
import { CellText, Sheet } from "@/fleet/screen"
import { releaseQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/catalog/release/$releaseId")({
  head: () => ({ meta: [{ title: "Release · PBI-Ops" }] }),
  validateSearch: (search: Record<string, unknown>): { since?: string } => ({
    since: typeof search.since === "string" && search.since !== "" ? search.since : undefined,
  }),
  component: ReleasePage,
})

function Section({ id, title, lead, children }: { id: string; title: string; lead?: React.ReactNode; children: React.ReactNode }) {
  return (
    <section aria-labelledby={id} className="flex max-w-3xl flex-col gap-3">
      <div className="flex flex-col gap-1">
        <h2 id={id} className="type-subtitle">
          {title}
        </h2>
        {lead ? <p className="max-w-[66ch] type-ui text-ink-soft">{lead}</p> : null}
      </div>
      {children}
    </section>
  )
}

/**
 * How far the release has got, environment by environment, and where it goes next. Shown where customers
 * live in more than one environment; with one there is no path to follow.
 */
function Places({ detail }: { detail: ReleaseDetail }) {
  const places = detail.environments ?? []
  if (places.length < 2) return null
  const next = detail.promoteTo

  return (
    <Section
      id="places"
      title="Where it is"
      lead="A release goes to one environment at a time, first to last. This counts what plans published: a report someone published by hand is not known here."
    >
      <ol className="divide-y divide-line border-y border-line">
        {places.map((place) => (
          <li key={place.name} className="flex flex-wrap items-baseline justify-between gap-x-6 gap-y-1 py-2.5">
            <span className="type-ui font-medium wrap-anywhere text-ink">{place.name}</span>
            <span className="type-ui text-ink-soft">
              {place.onIt === 0
                ? "No customer is on it"
                : `${place.onIt.toLocaleString("en")} of ${place.customers.toLocaleString("en")} ${place.customers === 1 ? "customer is" : "customers are"} on it`}
              {place.have < place.customers ? `. ${(place.customers - place.have).toLocaleString("en")} do not have the report at all` : ""}
            </span>
          </li>
        ))}
      </ol>
      {next ? (
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <Button asChild>
            <Link to="/changes/rollout" search={{ release: detail.release.id, environment: next }}>
              Promote to {next}
            </Link>
          </Button>
          <span className="max-w-[62ch] type-caption text-ink-muted">
            Opens the rollout for {next}, which comes next. It writes a plan you read first.
          </span>
        </div>
      ) : null}
    </Section>
  )
}

/** What changed since another release of the same report, with a way to pick which. */
function Changes({ detail, releaseId }: { detail: ReleaseDetail; releaseId: string }) {
  const navigate = useNavigate()
  const { release, since, others, changes, contents, sameFile } = detail

  if (others.length === 0) {
    return (
      <Section id="changes" title="What changed">
        <p className="max-w-[66ch] type-ui text-ink-soft">This is the only release of this report, so there is nothing to compare it with.</p>
      </Section>
    )
  }

  return (
    <Section
      id="changes"
      title={since ? `What changed since release ${since.version}` : "What changed"}
      lead="Compared by what the files declare: parameters, what the report reads, the reports it needs beside it, its pages. How it looks is not compared, so a moved column or a new colour does not show here."
    >
      <div className="flex min-w-0 flex-col gap-1.5">
        <label htmlFor="since" className="type-ui font-medium text-ink">
          Compare with
        </label>
        <Select
          value={since?.id ?? ""}
          onValueChange={(value) => void navigate({ to: "/catalog/release/$releaseId", params: { releaseId }, search: { since: value }, replace: true })}
        >
          <SelectTrigger id="since" className="w-full sm:w-[28rem]">
            <SelectValue placeholder="Choose a release" />
          </SelectTrigger>
          <SelectContent>
            {others.map((other) => (
              <SelectItem key={other.id} value={other.id}>
                Release {other.version}, uploaded {when(other.uploadedAt)}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </div>

      {!since ? null : sameFile ? (
        <p className="max-w-[66ch] type-ui text-ink-soft">
          Release {release.version} and release {since.version} are the same file.
        </p>
      ) : !contents.readable ? (
        <p className="max-w-[66ch] type-ui text-ink-soft">{contents.unreadable} So the two could not be compared.</p>
      ) : changes.length === 0 ? (
        <p className="max-w-[66ch] type-ui text-ink-soft">
          Nothing the files declare differs. The files are not the same, so the difference is in how the report looks
          or is laid out, or the other release could not be read.
        </p>
      ) : (
        <ChangesList changes={changes} />
      )}
    </Section>
  )
}

/** What the file declares, so it can be read without opening the file. */
function Contents({ detail }: { detail: ReleaseDetail }) {
  const { contents } = detail
  if (!contents.readable) return null
  const nothing =
    contents.parameters.length + contents.dataSources.length + contents.datasets.length + contents.subreports.length + contents.pages.length === 0

  return (
    <Section id="contents" title="What is in it" lead="Read from the file. Where a data source points and what a dataset asks are not shown: either can hold something secret.">
      {nothing ? <p className="type-ui text-ink-soft">The file declares no parameters, data sources, datasets, subreports or pages.</p> : null}

      {contents.parameters.length > 0 ? (
        <div className="flex flex-col gap-1.5">
          <h3 className="type-ui font-semibold text-ink">Parameters</h3>
          <Sheet>
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Parameter</TableHead>
                  <TableHead>Type</TableHead>
                  <TableHead>Value</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {contents.parameters.map((parameter) => (
                  <TableRow key={parameter.name}>
                    <TableCell>
                      <CellText className="max-w-[32ch] min-w-[12ch] type-data break-words text-ink">{parameter.name}</CellText>
                    </TableCell>
                    <TableCell className="whitespace-nowrap">
                      {parameter.dataType}
                      {parameter.multiValue ? ", several" : ""}
                      {parameter.hidden ? ", hidden" : ""}
                    </TableCell>
                    <TableCell>
                      <CellText className="max-w-[40ch] min-w-[16ch] text-ink-soft">
                        {parameter.needsValue
                          ? "Needs one"
                          : parameter.defaultValues.length > 0
                            ? `Defaults to ${parameter.defaultValues.slice(0, 3).join(", ")}${parameter.defaultValues.length > 3 ? " and more" : ""}`
                            : "Has a default, or may be left empty"}
                        {parameter.choices > 0 ? `. One of ${parameter.choices.toLocaleString("en")} choices` : ""}
                      </CellText>
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </Sheet>
        </div>
      ) : null}

      {(
        [
          ["Data sources", contents.dataSources.map((x) => `${x.name}${x.provider ? ` (${x.provider})` : " (shared)"}`)],
          ["Datasets", contents.datasets.map((x) => `${x.name}, ${x.fields.toLocaleString("en")} ${x.fields === 1 ? "field" : "fields"}${x.dataSource ? `, from ${x.dataSource}` : ""}`)],
          ["Subreports", contents.subreports],
          ["Pages", contents.pages],
        ] as const
      )
        .filter(([, names]) => names.length > 0)
        .map(([title, names]) => (
          <div key={title} className="flex flex-col gap-1.5">
            <h3 className="type-ui font-semibold text-ink">{title}</h3>
            <ul className="divide-y divide-line border-y border-line">
              {names.map((name) => (
                <li key={name} className="py-2 type-ui wrap-anywhere text-ink">
                  {name}
                </li>
              ))}
            </ul>
          </div>
        ))}

      {contents.carriesModel === null || contents.carriesModel === undefined ? null : (
        <p className="max-w-[66ch] type-ui text-ink-soft">
          {contents.carriesModel
            ? "The file carries its semantic model, so publishing it replaces the model too."
            : "The file carries no semantic model, so publishing it does not bring one."}
        </p>
      )}
    </Section>
  )
}

function ReleasePage() {
  const { releaseId } = Route.useParams()
  const { since } = Route.useSearch()
  const view = useQuery(releaseQuery(releaseId, since))

  if (view.isPending || view.isError || view.data === null) {
    return (
      <div className="flex flex-col gap-6 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
        <Link to="/catalog" className="inline-flex items-center gap-1.5 self-start type-ui text-ink-soft hover:text-ink">
          <ArrowLeftIcon aria-hidden className="size-4" />
          Catalog
        </Link>
        {view.isPending ? (
          <Skeleton className="h-64 w-full max-w-3xl" />
        ) : view.isError ? (
          <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read this release" className="max-w-3xl">
            The server did not answer. Reload the page to try again.
          </EmptyState>
        ) : (
          <EmptyState icon={SearchXIcon} title="No such release" className="max-w-3xl">
            It may have been deleted. Go back to the catalog to find the report and its releases.
          </EmptyState>
        )}
      </div>
    )
  }

  const detail = view.data
  const { release, checks, customersOnIt } = detail

  return (
    <div className="flex flex-col gap-10 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-col gap-3">
        <Link
          to="/catalog/item"
          search={{ name: release.name, kind: release.kind }}
          className="inline-flex items-center gap-1.5 self-start type-ui text-ink-soft hover:text-ink"
        >
          <ArrowLeftIcon aria-hidden className="size-4" />
          <span className="wrap-anywhere">{release.name}</span>
        </Link>
        <div className="flex flex-wrap items-center gap-3">
          <h1 className="type-title wrap-anywhere">
            {release.name}, release {release.version}
          </h1>
          <Badge variant="outline">{KIND[release.kind].one}</Badge>
          {release.latest ? <Badge variant="teal">Newest</Badge> : null}
        </div>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          <a
            href={`/api/releases/${release.id}/file`}
            download={release.fileName}
            className="wrap-anywhere text-blue underline underline-offset-4 hover:text-blue-deep"
          >
            {release.fileName}
          </a>
          , {bytes(release.size)}, uploaded {when(release.uploadedAt)} by <span className="wrap-anywhere">{release.uploadedBy}</span>.{" "}
          {customersOnIt === 0
            ? "As far as plans know, no customer is on this release."
            : `A plan last gave this release to ${customersOnIt.toLocaleString("en")} ${customersOnIt === 1 ? "customer" : "customers"}.`}
        </p>
        <Button asChild className="self-start">
          <Link to="/changes/rollout" search={{ release: release.id }}>
            Roll out
          </Link>
        </Button>
      </header>

      <Places detail={detail} />

      <Section
        id="checks"
        title="Checked before it goes out"
        lead={
          <>
            <span aria-live="polite">{checksSummary(checks)}</span> Held against the last import. Power BI
            is not asked and nothing is rendered: this says the pieces fit, not that the report shows the right
            numbers. Nothing here stops a rollout.
          </>
        }
      >
        <ChecksList checks={checks} />
      </Section>

      <Changes detail={detail} releaseId={releaseId} />
      <Contents detail={detail} />
    </div>
  )
}
