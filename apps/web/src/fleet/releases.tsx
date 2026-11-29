import type { CatalogKind, Release } from "@pbi-ops/api-client"
import { Button, Checkbox, EmptyState, Input, Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { Link, useNavigate } from "@tanstack/react-router"
import { PackageIcon } from "lucide-react"
import * as React from "react"
import { FormError } from "@/auth/form-error"
import { when } from "@/fleet/health"
import { Sheet } from "@/fleet/screen"
import { allReleasesQuery, decideCatalogItem, deleteRelease, releasesQuery, uploadRelease } from "@/lib/api"

const EXTENSION: Partial<Record<CatalogKind, string>> = { PaginatedReport: ".rdl", PowerBiReport: ".pbix" }

/** A file size in the unit a person would say it in. */
export function bytes(size: number) {
  if (size < 1024) return `${size} B`
  if (size < 1024 * 1024) return `${(size / 1024).toFixed(size < 10 * 1024 ? 1 : 0)} KB`
  return `${(size / (1024 * 1024)).toFixed(size < 10 * 1024 * 1024 ? 1 : 0)} MB`
}

function ReleaseRow({ release }: { release: Release }) {
  const remove = useMutation({ mutationFn: () => deleteRelease(release.id) })

  return (
    <TableRow>
      <TableCell>
        <div className="flex flex-col">
          <Link
            to="/catalog/release/$releaseId"
            params={{ releaseId: release.id }}
            aria-label={`Release ${release.version}: what changed and what was checked`}
            className="type-data font-medium text-ink underline underline-offset-4 hover:text-blue-deep"
          >
            {release.version}
          </Link>
          {release.latest ? <span className="type-caption text-ink-muted">Newest: the one plans publish</span> : null}
        </div>
      </TableCell>
      <TableCell>
        <div className="flex flex-col">
          <a
            href={`/api/releases/${release.id}/file`}
            download={release.fileName}
            className="text-blue underline underline-offset-4 hover:text-blue-deep"
          >
            {release.fileName}
          </a>
          <span className="type-caption text-ink-muted" data-numeric>
            {bytes(release.size)}
          </span>
        </div>
      </TableCell>
      <TableCell>
        <div className="flex flex-col">
          <span>{when(release.uploadedAt)}</span>
          <span className="type-caption text-ink-muted">{release.uploadedBy}</span>
          {release.promotedFrom ? <span className="type-caption text-ink-muted">Promoted from {release.promotedFrom}</span> : null}
        </div>
      </TableCell>
      <TableCell>
        <div className="flex flex-col items-end gap-1">
          <div className="flex items-center gap-3">
            <Button asChild size="xs">
              <Link to="/changes/rollout" search={{ release: release.id }}>
                Roll out
              </Link>
            </Button>
            <Button
              variant="outline"
              size="xs"
              disabled={remove.isPending}
              aria-label={`Delete release ${release.version}`}
              onClick={() => remove.mutate()}
            >
              Delete
            </Button>
          </div>
          {remove.isError ? (
            <span role="alert" className="max-w-[36ch] text-right type-caption whitespace-normal text-critical-fg">
              {remove.error.message}
            </span>
          ) : null}
        </div>
      </TableCell>
    </TableRow>
  )
}

/** The releases of one report: the files that a rollout publishes, and where a new one is uploaded. */
export function Releases({ name, kind }: { name: string; kind: CatalogKind }) {
  const view = useQuery(releasesQuery(name, kind))
  const [file, setFile] = React.useState<File | null>(null)
  const [version, setVersion] = React.useState("")
  const [problem, setProblem] = React.useState<string | null>(null)
  const picker = React.useRef<HTMLInputElement>(null)
  const extension = EXTENSION[kind]

  const upload = useMutation({
    mutationFn: () => uploadRelease(file!, name, version),
    onMutate: () => setProblem(null),
    onSuccess: (result) => {
      if ("problem" in result) return setProblem(result.problem)
      setFile(null)
      setVersion("")
      if (picker.current) picker.current.value = ""
    },
    onError: () => setProblem("The server did not answer. Try again."),
  })

  // A semantic model has no file of its own: it arrives with the report built on it.
  if (!extension) return null
  const releases = view.data?.releases ?? []

  return (
    <section aria-labelledby="releases" className="flex max-w-3xl flex-col gap-4">
      <div className="flex flex-col gap-1">
        <h2 id="releases" className="flex items-baseline gap-2 type-subtitle">
          Releases
          <span className="type-data text-ink-muted" data-numeric>
            {releases.length.toLocaleString("en")}
          </span>
        </h2>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          A release is a version of this report as a file. Uploading one publishes nothing: it goes out to customers
          through a rollout, which you read step by step first. Open a release to see what changed in it and what was
          checked before it goes out.
        </p>
      </div>

      {releases.length === 0 ? (
        <EmptyState icon={PackageIcon} title="No release yet">
          Until a release is uploaded, this report cannot be rolled out, and a new customer is set up without it.
        </EmptyState>
      ) : (
        <Sheet>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Version</TableHead>
                <TableHead>File</TableHead>
                <TableHead>Uploaded</TableHead>
                <TableHead>
                  <span className="sr-only">Actions</span>
                </TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {releases.map((release) => (
                <ReleaseRow key={release.id} release={release} />
              ))}
            </TableBody>
          </Table>
        </Sheet>
      )}

      <form
        className="flex flex-col gap-3 border-t border-line pt-4"
        onSubmit={(event) => {
          event.preventDefault()
          if (file) upload.mutate()
        }}
      >
        <h3 className="type-ui font-semibold text-ink">Upload a release</h3>
        {problem ? <FormError>{problem}</FormError> : null}
        <div className="flex flex-wrap items-end gap-4">
          <div className="flex min-w-0 flex-col gap-1.5">
            <label htmlFor="release-file" className="type-ui font-medium text-ink">
              Report file ({extension})
            </label>
            <Input
              ref={picker}
              id="release-file"
              type="file"
              accept={extension}
              className="w-full max-w-sm py-1"
              onChange={(event) => setFile(event.target.files?.[0] ?? null)}
            />
          </div>
          <div className="flex flex-col gap-1.5">
            <label htmlFor="release-version" className="type-ui font-medium text-ink">
              Version
            </label>
            <Input
              id="release-version"
              value={version}
              maxLength={50}
              placeholder="Next number"
              autoComplete="off"
              className="w-40"
              onChange={(event) => setVersion(event.target.value)}
            />
          </div>
          <Button type="submit" disabled={!file || upload.isPending}>
            Upload
          </Button>
        </div>
        {view.data ? (
          <p className="type-caption text-ink-muted" data-numeric>
            Up to {bytes(view.data.maximumBytes)}. Leave the version empty to number it for you.
          </p>
        ) : null}
      </form>
    </section>
  )
}

/** A file's name without its extension: what a report is called unless someone says otherwise. */
function nameOf(file: File) {
  return file.name.replace(/\.[^.]+$/, "")
}

/**
 * Where a report no customer has yet enters the catalog: its file is uploaded as the first release of a
 * new item, and that item's page opens. Nothing is published by it.
 *
 * It can be marked standard as it is added. That is how a standard set is declared before there is a
 * customer to work one out from, so the box starts ticked while the fleet has no customer.
 */
export function NewReport({ id, standardByDefault = false }: { id: string; standardByDefault?: boolean }) {
  const navigate = useNavigate()
  const limits = useQuery(allReleasesQuery)
  const [file, setFile] = React.useState<File | null>(null)
  // The name follows the file until someone types one of their own.
  const [typed, setTyped] = React.useState<string | null>(null)
  const [version, setVersion] = React.useState("")
  const [problem, setProblem] = React.useState<string | null>(null)
  // Null until someone chooses: the starting point depends on whether there is a fleet to work the standard set out from.
  const [standardChosen, setStandardChosen] = React.useState<boolean | null>(null)
  const standard = standardChosen ?? standardByDefault
  const name = typed ?? (file ? nameOf(file) : "")

  const upload = useMutation({
    mutationFn: async () => {
      const result = await uploadRelease(file!, name.trim(), version)
      // The ruling is made on the item the file became, under the name and kind the server gave it.
      if ("release" in result && standard) await decideCatalogItem(result.release.name, result.release.kind, true)
      return result
    },
    onMutate: () => setProblem(null),
    onSuccess: (result) => {
      if ("problem" in result) return setProblem(result.problem)
      void navigate({ to: "/catalog/item", search: { name: result.release.name, kind: result.release.kind } })
    },
    onError: () => setProblem("The server did not answer. Try again."),
  })

  return (
    <form
      id={id}
      aria-labelledby={`${id}-title`}
      className="flex max-w-3xl flex-col gap-3 border-y border-line py-4"
      onSubmit={(event) => {
        event.preventDefault()
        if (file && name.trim()) upload.mutate()
      }}
    >
      <div className="flex flex-col gap-1">
        <h2 id={`${id}-title`} className="type-subtitle">
          Add a report
        </h2>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          For a report no customer has yet. Its file becomes the first release of a new item in the catalog. Adding it
          publishes nothing. It reaches customers through a rollout, or with onboarding when it is standard, and
          either way you read the plan step by step first.
        </p>
      </div>
      {problem ? <FormError>{problem}</FormError> : null}
      <div className="flex flex-wrap items-end gap-4">
        <div className="flex min-w-0 flex-col gap-1.5">
          <label htmlFor={`${id}-file`} className="type-ui font-medium text-ink">
            Report file (.rdl or .pbix)
          </label>
          <Input
            id={`${id}-file`}
            type="file"
            accept=".rdl,.pbix"
            className="w-full max-w-sm py-1"
            onChange={(event) => setFile(event.target.files?.[0] ?? null)}
          />
        </div>
        <div className="flex min-w-0 flex-col gap-1.5">
          <label htmlFor={`${id}-name`} className="type-ui font-medium text-ink">
            Name
          </label>
          <Input
            id={`${id}-name`}
            value={name}
            maxLength={400}
            placeholder="The file's name"
            autoComplete="off"
            spellCheck={false}
            className="w-64 max-w-full"
            onChange={(event) => setTyped(event.target.value)}
          />
        </div>
        <div className="flex flex-col gap-1.5">
          <label htmlFor={`${id}-version`} className="type-ui font-medium text-ink">
            Version
          </label>
          <Input
            id={`${id}-version`}
            value={version}
            maxLength={50}
            placeholder="Next number"
            autoComplete="off"
            className="w-40"
            onChange={(event) => setVersion(event.target.value)}
          />
        </div>
      </div>
      <label htmlFor={`${id}-standard`} className="flex cursor-pointer items-start gap-3">
        <Checkbox id={`${id}-standard`} className="mt-0.5" checked={standard} onCheckedChange={(on) => setStandardChosen(on === true)} />
        <span className="flex flex-col">
          <span className="type-ui font-medium text-ink">Make it standard</span>
          <span className="max-w-[58ch] type-caption text-ink-muted">
            Every customer you onboard from now on is given it. Customers that exist already are shown as lacking it
            until a rollout gives it to them.
          </span>
        </span>
      </label>
      <Button type="submit" className="self-start" disabled={!file || !name.trim() || upload.isPending}>
        Add to the catalog
      </Button>
      <p className="max-w-[62ch] type-caption text-ink-muted">
        {limits.data ? <span data-numeric>Up to {bytes(limits.data.maximumBytes)}. </span> : null}
        The name is what the report is called in every workspace it is published to. If the catalog has a report of
        this name and kind already, the file becomes a new release of that one.
      </p>
    </form>
  )
}
