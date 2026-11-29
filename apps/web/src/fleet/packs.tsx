import type { PackSuggestion } from "@pbi-ops/api-client"
import { Button, Skeleton } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { Link, useNavigate, useRouteContext } from "@tanstack/react-router"
import * as React from "react"
import { Field } from "@/auth/field"
import { FormError } from "@/auth/form-error"
import { createPack, FieldError, type PackItemKey, packsQuery } from "@/lib/api"

function count(value: number, one: string, many: string) {
  return `${value.toLocaleString("en")} ${value === 1 ? one : many}`
}

/** The first few names, then how many more there are. */
export function listed(names: string[], show = 3) {
  return names.slice(0, show).join(", ") + (names.length > show ? ` and ${(names.length - show).toLocaleString("en")} more` : "")
}

/**
 * Names a new pack and makes it. Nothing in Power BI changes; the pack opens so its reports and
 * customers can be chosen.
 */
function NamePack({
  label,
  submit,
  items = [],
  customerIds = [],
  hint,
}: {
  label: string
  submit: string
  items?: PackItemKey[]
  customerIds?: string[]
  hint?: string
}) {
  const navigate = useNavigate()
  const [name, setName] = React.useState("")
  const [problem, setProblem] = React.useState<{ field?: string; form?: string }>({})

  const create = useMutation({
    mutationFn: () => createPack({ name, items, customerIds }),
    onMutate: () => setProblem({}),
    onError: (error) =>
      setProblem(
        error instanceof FieldError && Object.keys(error.fields).length > 0
          ? { field: Object.values(error.fields)[0]?.[0] }
          : { form: error.message }
      ),
    onSuccess: (id) => void navigate({ to: "/catalog/pack/$packId", params: { packId: id } }),
  })

  return (
    <form
      className="flex max-w-xl flex-col gap-3"
      noValidate
      onSubmit={(event) => {
        event.preventDefault()
        create.mutate()
      }}
    >
      {problem.form ? <FormError>{problem.form}</FormError> : null}
      {/* Side by side where there is room; on a phone the button follows the field and its hint. */}
      <div className="flex flex-col gap-3 sm:flex-row sm:items-start">
        <div className="min-w-0 grow">
          <Field
            label={label}
            value={name}
            onChange={(event) => {
              setName(event.target.value)
              setProblem({})
            }}
            autoComplete="off"
            placeholder="Premium"
            maxLength={100}
            error={problem.field}
            hint={hint}
          />
        </div>
        {/* Lined up with the input, under a label of one line. */}
        <Button type="submit" className="self-start sm:mt-[1.875rem]" disabled={create.isPending}>
          {submit}
        </Button>
      </div>
    </form>
  )
}

/** Items the same customers have, shown so it can be named and made a pack in one step. */
function Suggestion({ suggestion, canEdit }: { suggestion: PackSuggestion; canEdit: boolean }) {
  const reports = suggestion.items.filter((x) => x.kind !== "SemanticModel").length
  const models = suggestion.items.length - reports
  const what = [reports > 0 ? count(reports, "report", "reports") : null, models > 0 ? count(models, "semantic model", "semantic models") : null]
    .filter(Boolean)
    .join(" and ")

  return (
    <li className="flex flex-col gap-3 py-4">
      <div className="flex flex-col gap-1">
        <h4 className="type-ui font-medium text-ink">
          {what} that the same {count(suggestion.customers.length, "customer has", "customers have")}
        </h4>
        <p className="max-w-[66ch] type-ui break-words text-ink-soft">{listed([...new Set(suggestion.items.map((x) => x.name))], 4)}.</p>
      </div>
      {canEdit ? (
        <NamePack
          label="Call it"
          submit="Make it a pack"
          items={suggestion.items.map((x) => ({ name: x.name, kind: x.kind }))}
          customerIds={suggestion.customers.map((x) => x.id)}
          hint="Those customers are given the pack. You can change both afterwards."
        />
      ) : null}
    </li>
  )
}

/** The packs, on the catalog screen: what exists, what looks like a pack already, and a way to start one. */
export function PacksSection() {
  const { operator } = useRouteContext({ from: "/_app" })
  const canEdit = operator.role !== "Viewer"
  const packs = useQuery(packsQuery)
  const [adding, setAdding] = React.useState(false)

  if (packs.isPending) return <Skeleton className="h-24 w-full max-w-3xl" />
  // The catalog below still reads; a pack list that did not load is said once, in place.
  if (packs.isError) {
    return (
      <p role="alert" className="type-ui text-critical-fg">
        The packs could not be read. Reload the page to try again.
      </p>
    )
  }

  const { packs: list, suggestions } = packs.data

  return (
    <section aria-labelledby="packs" className="flex max-w-3xl flex-col gap-4">
      <div className="flex flex-col gap-1">
        <h2 id="packs" className="flex items-baseline gap-2 type-subtitle">
          Packs
          <span className="type-data text-ink-muted" data-numeric>
            {list.length.toLocaleString("en")}
          </span>
        </h2>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          Reports only some customers get: an add-on, a module, a tier. A customer given a pack is expected to have what
          is in it, on top of the standard set. Making a pack or giving it to someone changes nothing in Power BI.
        </p>
      </div>

      {list.length > 0 ? (
        <ul className="divide-y divide-line border-y border-line">
          {list.map((pack) => (
            <li key={pack.id} className="flex flex-wrap items-baseline justify-between gap-x-6 gap-y-1 py-2.5">
              <Link
                to="/catalog/pack/$packId"
                params={{ packId: pack.id }}
                className="type-ui font-medium text-ink underline-offset-4 hover:underline"
              >
                {pack.name}
              </Link>
              <span className="flex flex-wrap items-baseline gap-x-4 type-ui text-ink-soft">
                <span>
                  {count(pack.items, "item", "items")}, {count(pack.customers, "customer", "customers")}
                </span>
                {pack.withGaps > 0 ? (
                  <span className="font-medium text-attention-fg">{count(pack.withGaps, "customer lacks", "customers lack")} part of it</span>
                ) : null}
                {pack.notGiven > 0 ? <span>{count(pack.notGiven, "customer has", "customers have")} some of it without the pack</span> : null}
              </span>
            </li>
          ))}
        </ul>
      ) : null}

      {suggestions.length > 0 ? (
        <div className="flex flex-col">
          <h3 className="type-ui font-semibold text-ink">{suggestions.length === 1 ? "This looks like a pack" : "These look like packs"}</h3>
          <p className="max-w-[66ch] type-ui text-ink-soft">
            Worked out from what customers have: reports that are not standard and that mostly the same customers hold.
          </p>
          <ul className="mt-2 divide-y divide-line border-y border-line">
            {suggestions.map((suggestion) => (
              <Suggestion key={suggestion.items.map((x) => `${x.kind}:${x.name}`).join("|")} suggestion={suggestion} canEdit={canEdit} />
            ))}
          </ul>
        </div>
      ) : null}

      {canEdit ? (
        adding ? (
          <NamePack label="Name of the new pack" submit="Make the pack" hint="It starts empty. You choose its reports and customers next." />
        ) : (
          <Button type="button" variant="outline" className="self-start" onClick={() => setAdding(true)}>
            New pack
          </Button>
        )
      ) : null}
    </section>
  )
}
