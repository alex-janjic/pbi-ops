import type { PackDetail } from "@pbi-ops/api-client"
import {
  Button,
  Checkbox,
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
  EmptyState,
  Input,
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
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router"
import { ArrowLeftIcon, PackageIcon, SearchXIcon, ServerOffIcon } from "lucide-react"
import * as React from "react"
import { Field } from "@/auth/field"
import { KIND } from "@/fleet/catalog"
import { PlanButton } from "@/fleet/changes"
import { CellText, CustomerLink, Figures, Sheet } from "@/fleet/screen"
import { deletePack, FieldError, givePack, type PackItemKey, packQuery, savePack } from "@/lib/api"

export const Route = createFileRoute("/_app/catalog/pack/$packId")({
  head: () => ({ meta: [{ title: "Pack · PBI-Ops" }] }),
  component: PackPage,
})

const SHOWN = 300

function keyOf(item: PackItemKey) {
  return `${item.kind}:${item.name}`
}

/** The pack's name, with a way to change it in place. */
function Name({ pack, canEdit }: { pack: PackDetail; canEdit: boolean }) {
  const [editing, setEditing] = React.useState(false)
  const [name, setName] = React.useState(pack.name)
  const [problem, setProblem] = React.useState<string | null>(null)

  const rename = useMutation({
    mutationFn: () => savePack(pack.id, { name }),
    onMutate: () => setProblem(null),
    onError: (error) => setProblem(error instanceof FieldError ? (Object.values(error.fields)[0]?.[0] ?? error.message) : error.message),
    onSuccess: () => setEditing(false),
  })

  if (!editing) {
    return (
      <div className="flex flex-wrap items-center gap-3">
        <h1 className="type-title break-words">{pack.name}</h1>
        {canEdit ? (
          <Button
            type="button"
            variant="ghost"
            size="sm"
            onClick={() => {
              setName(pack.name)
              setEditing(true)
            }}
          >
            Rename
          </Button>
        ) : null}
      </div>
    )
  }

  return (
    <form
      className="flex max-w-xl flex-col gap-3 sm:flex-row sm:items-start"
      noValidate
      onSubmit={(event) => {
        event.preventDefault()
        rename.mutate()
      }}
    >
      <h1 className="sr-only">{pack.name}</h1>
      <div className="min-w-0 grow">
        <Field
          label="Name of the pack"
          value={name}
          autoFocus
          maxLength={100}
          autoComplete="off"
          onChange={(event) => {
            setName(event.target.value)
            setProblem(null)
          }}
          error={problem ?? undefined}
        />
      </div>
      <div className="flex gap-2 sm:mt-[1.875rem]">
        <Button type="submit" disabled={rename.isPending}>
          Save
        </Button>
        <Button type="button" variant="ghost" onClick={() => setEditing(false)}>
          Cancel
        </Button>
      </div>
    </form>
  )
}

function Remove({ pack }: { pack: PackDetail }) {
  const navigate = useNavigate()
  const remove = useMutation({
    mutationFn: () => deletePack(pack.id),
    onSuccess: () => void navigate({ to: "/catalog" }),
  })

  return (
    <Dialog>
      <DialogTrigger asChild>
        <Button type="button" variant="outline" size="sm" className="self-start">
          Remove this pack
        </Button>
      </DialogTrigger>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Remove {pack.name}?</DialogTitle>
          <DialogDescription>
            The pack goes, and with it the record of who was given it. Its reports stay where they are, in the catalog
            and with every customer that has them. Nothing in Power BI changes.
          </DialogDescription>
        </DialogHeader>
        {remove.isError ? (
          <p role="alert" className="type-caption text-critical-fg">
            {remove.error.message}
          </p>
        ) : null}
        <DialogFooter>
          <Button type="button" variant="destructive" disabled={remove.isPending} onClick={() => remove.mutate()}>
            Remove the pack
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

/** What is in the pack, and a way to add from the catalog. */
function Items({ pack, canEdit }: { pack: PackDetail; canEdit: boolean }) {
  const [adding, setAdding] = React.useState(false)
  const [search, setSearch] = React.useState("")
  const [picked, setPicked] = React.useState<ReadonlySet<string>>(new Set())
  const current = pack.items.map((x) => ({ name: x.name, kind: x.kind }))

  const save = useMutation({
    mutationFn: (items: PackItemKey[]) => savePack(pack.id, { items }),
    onSuccess: () => {
      setAdding(false)
      setPicked(new Set())
      setSearch("")
    },
  })

  const needle = search.trim().toLowerCase()
  const candidates = pack.candidates.filter((x) => needle === "" || x.name.toLowerCase().includes(needle))
  const chosen = pack.candidates.filter((x) => picked.has(keyOf(x)))
  // Adding an item most customers have stops it being taken as standard, which is worth saying before it happens.
  const wasStandard = chosen.filter((x) => x.isStandard && !x.decided).length
  const ruledStandard = chosen.filter((x) => x.isStandard && x.decided).length

  return (
    <section aria-labelledby="items" className="flex max-w-5xl flex-col gap-3">
      <h2 id="items" className="flex items-baseline gap-2 type-subtitle">
        In this pack
        <span className="type-data text-ink-muted" data-numeric>
          {pack.items.length.toLocaleString("en")}
        </span>
      </h2>

      {pack.items.length === 0 ? (
        <EmptyState icon={PackageIcon} title="Nothing in this pack yet" className="max-w-3xl">
          Add the reports that come with it. Until then, giving it to a customer expects nothing of that customer.
        </EmptyState>
      ) : (
        <Sheet>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Item</TableHead>
                <TableHead className="text-right">Customers that have it</TableHead>
                <TableHead>Release</TableHead>
                {canEdit ? <TableHead className="sr-only">Remove</TableHead> : null}
              </TableRow>
            </TableHeader>
            <TableBody>
              {pack.items.map((item) => (
                <TableRow key={keyOf(item)}>
                  <TableCell>
                    <div className="flex flex-col">
                      <Link
                        to="/catalog/item"
                        search={{ name: item.name, kind: item.kind }}
                        className="font-medium text-ink underline-offset-4 hover:underline"
                      >
                        <CellText className="max-w-[48ch] min-w-[18ch] break-words">{item.name}</CellText>
                      </Link>
                      <span className="type-caption text-ink-muted">{KIND[item.kind].one}</span>
                    </div>
                  </TableCell>
                  <TableCell className="text-right type-data" data-numeric>
                    {item.customers.toLocaleString("en")}
                  </TableCell>
                  <TableCell className="text-ink-soft">
                    {item.kind === "SemanticModel" ? (
                      "Comes with its report"
                    ) : item.hasRelease ? (
                      "Uploaded"
                    ) : (
                      <span className="text-attention-fg">None uploaded, so a plan cannot publish it</span>
                    )}
                  </TableCell>
                  {canEdit ? (
                    <TableCell className="text-right">
                      <Button
                        type="button"
                        variant="ghost"
                        size="sm"
                        disabled={save.isPending}
                        aria-label={`Take ${item.name} out of the pack`}
                        onClick={() => save.mutate(current.filter((x) => keyOf(x) !== keyOf(item)))}
                      >
                        Take out
                      </Button>
                    </TableCell>
                  ) : null}
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Sheet>
      )}

      {save.isError ? (
        <p role="alert" className="type-caption text-critical-fg">
          {save.error instanceof FieldError ? (Object.values(save.error.fields)[0]?.[0] ?? save.error.message) : save.error.message}
        </p>
      ) : null}

      {canEdit && !adding ? (
        <Button type="button" variant="outline" className="self-start" onClick={() => setAdding(true)}>
          Add from the catalog
        </Button>
      ) : null}

      {canEdit && adding ? (
        <form
          aria-label="Add items to the pack"
          className="flex max-w-3xl flex-col gap-3 border-y border-line py-5"
          onSubmit={(event) => {
            event.preventDefault()
            save.mutate([...current, ...chosen.map((x) => ({ name: x.name, kind: x.kind }))])
          }}
        >
          <Input
            type="search"
            aria-label="Search the catalog"
            placeholder="Search the catalog"
            value={search}
            onChange={(event) => setSearch(event.target.value)}
            className="w-full sm:w-80"
          />
          {candidates.length === 0 ? (
            <p className="type-ui text-ink-soft">
              {pack.candidates.length === 0 ? "Everything in the catalog is in this pack already." : "Nothing in the catalog matches."}
            </p>
          ) : (
            <ul className="max-h-80 divide-y divide-line overflow-y-auto border-y border-line">
              {candidates.slice(0, SHOWN).map((item) => {
                const id = `add-${keyOf(item)}`
                return (
                  <li key={id} className="flex items-start gap-3 py-2">
                    <Checkbox
                      id={id}
                      className="mt-0.5"
                      checked={picked.has(keyOf(item))}
                      onCheckedChange={(on) =>
                        setPicked((previous) => {
                          const next = new Set(previous)
                          if (on === true) next.add(keyOf(item))
                          else next.delete(keyOf(item))
                          return next
                        })
                      }
                    />
                    <label htmlFor={id} className="flex min-w-0 grow flex-wrap items-baseline justify-between gap-x-4">
                      <span className="min-w-0 type-ui break-words text-ink">{item.name}</span>
                      <span className="type-caption text-ink-muted">
                        {KIND[item.kind].one}, {item.customers.toLocaleString("en")} {item.customers === 1 ? "customer" : "customers"}
                        {item.isStandard ? ", standard" : ""}
                        {item.otherPacks.length > 0 ? `, in ${item.otherPacks.join(", ")}` : ""}
                      </span>
                    </label>
                  </li>
                )
              })}
            </ul>
          )}
          {candidates.length > SHOWN ? (
            <p className="type-caption text-ink-muted">Showing the first {SHOWN}. Search to narrow the list.</p>
          ) : null}
          {wasStandard > 0 ? (
            <p className="max-w-[66ch] type-caption text-ink-soft">
              {wasStandard === 1 ? "1 of these is" : `${wasStandard} of these are`} taken as standard because most
              customers have {wasStandard === 1 ? "it" : "them"}. In a pack, {wasStandard === 1 ? "it is" : "they are"}{" "}
              expected only of the customers given the pack.
            </p>
          ) : null}
          {ruledStandard > 0 ? (
            <p className="max-w-[66ch] type-caption text-ink-soft">
              {ruledStandard === 1 ? "1 of these was" : `${ruledStandard} of these were`} ruled standard, so every
              customer stays expected to have {ruledStandard === 1 ? "it" : "them"}, pack or not. Undo the ruling in
              the catalog to change that.
            </p>
          ) : null}
          <div className="flex gap-2">
            <Button type="submit" disabled={chosen.length === 0 || save.isPending}>
              {chosen.length === 0 ? "Add" : `Add ${chosen.length.toLocaleString("en")}`}
            </Button>
            <Button
              type="button"
              variant="ghost"
              onClick={() => {
                setAdding(false)
                setPicked(new Set())
                setSearch("")
              }}
            >
              Cancel
            </Button>
          </div>
        </form>
      ) : null}
    </section>
  )
}

/** Who was given the pack, and how much of it each customer has. */
function Customers({ pack, canEdit }: { pack: PackDetail; canEdit: boolean }) {
  const [search, setSearch] = React.useState("")
  const [only, setOnly] = React.useState(false)
  const total = pack.items.length

  const give = useMutation({ mutationFn: (change: { customerId: string; given: boolean }) => givePack(pack.id, change.customerId, change.given) })
  const giveMany = useMutation({ mutationFn: (customerIds: string[]) => savePack(pack.id, { customerIds }) })

  const given = pack.customers.filter((x) => x.given)
  const gaps = given.filter((x) => x.has < total).length
  // Customers that have at least half of it look like they bought it; one stray report does not.
  const likely = pack.customers.filter((x) => !x.given && total > 0 && x.has * 2 >= total)
  const stray = pack.customers.filter((x) => !x.given && x.has > 0).length

  const needle = search.trim().toLowerCase()
  const shown = pack.customers.filter((x) => (needle === "" || x.name.toLowerCase().includes(needle)) && (!only || x.given || x.has > 0))

  return (
    <section aria-labelledby="customers" className="flex max-w-5xl flex-col gap-4">
      <h2 id="customers" className="type-subtitle">
        Customers
      </h2>

      <Figures
        figures={[
          { label: "Given the pack", value: given.length },
          { label: "Of those, lacking part of it", value: gaps, tone: "attention" },
          { label: "Have some of it without the pack", value: stray, tone: "attention" },
        ]}
      />

      {gaps > 0 ? (
        <PlanButton
          request={{ kind: "Repair", customerId: null, repair: { rules: ["missing-standard"] } }}
          hint="Writes a plan that publishes what customers should have and lack, across the fleet. You read it before anything happens."
        >
          Plan a repair
        </PlanButton>
      ) : null}

      {canEdit && likely.length > 0 ? (
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={giveMany.isPending}
            onClick={() => giveMany.mutate([...given, ...likely].map((x) => x.id))}
          >
            Give it to the {likely.length.toLocaleString("en")} that have at least half of it
          </Button>
          <span role={giveMany.isError ? "alert" : undefined} className="max-w-[62ch] type-caption text-ink-muted">
            {giveMany.isError
              ? giveMany.error.message
              : `${likely.length === 1 ? "A customer that has" : "Customers that have"} most of a pack usually bought it. Nothing in Power BI changes.`}
          </span>
        </div>
      ) : null}

      <div className="flex flex-wrap items-center gap-x-6 gap-y-3">
        <Input
          type="search"
          aria-label="Search customers"
          placeholder="Search customers"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
          className="w-full sm:w-80"
        />
        <div className="flex items-center gap-2">
          <Checkbox id="only-involved" checked={only} onCheckedChange={(on) => setOnly(on === true)} />
          <label htmlFor="only-involved" className="type-ui text-ink">
            Only customers that have the pack or some of it
          </label>
        </div>
      </div>

      {give.isError ? (
        <p role="alert" className="type-caption text-critical-fg">
          {give.error.message}
        </p>
      ) : null}

      {pack.customers.length === 0 ? (
        <EmptyState icon={SearchXIcon} title="No customers yet" className="max-w-3xl">
          Give the pack to a customer while onboarding it, or here once it exists.
        </EmptyState>
      ) : shown.length === 0 ? (
        <EmptyState icon={SearchXIcon} title="No customer matches" className="max-w-3xl">
          Clear the search, or show every customer.
        </EmptyState>
      ) : (
        <>
          <Sheet>
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>Customer</TableHead>
                  <TableHead className="text-right">Has</TableHead>
                  <TableHead>Status</TableHead>
                  <TableHead>Given</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {shown.slice(0, SHOWN).map((customer) => (
                  <TableRow key={customer.id}>
                    <TableCell>
                      <CustomerLink customer={customer} />
                    </TableCell>
                    <TableCell className="text-right whitespace-nowrap type-data" data-numeric>
                      {customer.has.toLocaleString("en")} of {total.toLocaleString("en")}
                    </TableCell>
                    <TableCell>
                      {customer.given && customer.has < total ? (
                        <span className="font-medium text-attention-fg">
                          Lacks {(total - customer.has).toLocaleString("en")}
                        </span>
                      ) : customer.given ? (
                        <span className="text-ink-soft">{total === 0 ? "Nothing expected" : "Has all of it"}</span>
                      ) : customer.has > 0 ? (
                        <span className="text-ink-soft">Has some of it without the pack</span>
                      ) : null}
                    </TableCell>
                    <TableCell>
                      <Switch
                        checked={customer.given}
                        disabled={!canEdit || give.isPending}
                        aria-label={`${customer.name} has the pack ${pack.name}`}
                        onCheckedChange={(on) => give.mutate({ customerId: customer.id, given: on })}
                      />
                    </TableCell>
                  </TableRow>
                ))}
              </TableBody>
            </Table>
          </Sheet>
          <p className="type-caption text-ink-muted">
            Showing {Math.min(shown.length, SHOWN).toLocaleString("en")} of {pack.customers.length.toLocaleString("en")}.
            {shown.length > SHOWN ? " Search to narrow the list." : ""}
          </p>
        </>
      )}
    </section>
  )
}

function PackPage() {
  const { packId } = Route.useParams()
  const { operator } = Route.useRouteContext()
  const canEdit = operator.role !== "Viewer"
  const detail = useQuery(packQuery(packId))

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
          <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read this pack" className="max-w-3xl">
            The server did not answer. Reload the page to try again.
          </EmptyState>
        ) : (
          <EmptyState icon={SearchXIcon} title="No such pack" className="max-w-3xl">
            It may have been removed. Go back to the catalog to see the packs there are.
          </EmptyState>
        )}
      </div>
    )
  }

  const pack = detail.data

  return (
    <div className="flex flex-col gap-10 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <header className="flex flex-col gap-3">
        {back}
        <Name pack={pack} canEdit={canEdit} />
        <p className="max-w-[66ch] type-ui text-ink-soft">
          A customer given this pack is expected to have what is in it, on top of the standard set. What is missing
          shows as a finding and a repair publishes it. Changing the pack, or who has it, changes nothing in Power BI.
        </p>
      </header>

      <Items pack={pack} canEdit={canEdit} />
      <Customers pack={pack} canEdit={canEdit} />
      {canEdit ? <Remove pack={pack} /> : null}
    </div>
  )
}
