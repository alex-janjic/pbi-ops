import type { RolloutTarget } from "@pbi-ops/api-client"
import { Button, Checkbox, cn, EmptyState, Input, Skeleton } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router"
import { ArrowLeftIcon, SearchXIcon, ServerOffIcon } from "lucide-react"
import * as React from "react"
import { Field } from "@/auth/field"
import { FormError, SERVER_UNREACHABLE } from "@/auth/form-error"
import { KIND } from "@/fleet/catalog"
import { LimitNotice, LockNotice } from "@/fleet/changes"
import { ChecksList, checksSummary } from "@/fleet/release-review"
import { allReleasesQuery, catalogItemQuery, createPlan, customersQuery, plansQuery, queryClient, releaseQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/changes/rollout")({
  head: () => ({ meta: [{ title: "Roll out a release · PBI-Ops" }] }),
  validateSearch: (search: Record<string, unknown>): { release?: string; environment?: string } => ({
    release: typeof search.release === "string" ? search.release : undefined,
    environment: typeof search.environment === "string" && search.environment !== "" ? search.environment : undefined,
  }),
  component: RolloutPage,
})

function whole(value: string) {
  return /^\d+$/.test(value.trim()) ? Number(value.trim()) : null
}

function RolloutPage() {
  const { release: releaseId, environment: asked } = Route.useSearch()
  const navigate = useNavigate()
  const releases = useQuery(allReleasesQuery)
  const plans = useQuery(plansQuery)
  const release = releases.data?.releases.find((x) => x.id === releaseId)
  const item = useQuery({ ...catalogItemQuery(release?.name ?? "", release?.kind ?? "PaginatedReport"), enabled: release !== undefined })

  // Where customers live in several environments a release goes to one at a time. Asked for by name it is that
  // one; otherwise the one after where it has got to, or the first.
  const overall = useQuery({ ...releaseQuery(releaseId ?? ""), enabled: release !== undefined })
  const places = overall.data?.environments ?? []
  const several = places.length > 1
  const [chosenPlace, setPlace] = React.useState<string | null>(null)
  const environment = several
    ? (chosenPlace ?? places.find((x) => x.name.toLowerCase() === asked?.toLowerCase())?.name ?? overall.data?.promoteTo ?? places[0].name)
    : undefined
  const place = places.find((x) => x.name === environment)

  // What the release was checked against, for the customers it would go to. It informs; the form works without it.
  const review = useQuery({ ...releaseQuery(releaseId ?? "", undefined, environment), enabled: release !== undefined && overall.data !== undefined })
  const found = (review.data?.checks ?? []).filter((x) => x.status !== "Ok")

  const customers = useQuery(customersQuery)
  const [chosen, setTarget] = React.useState<RolloutTarget | "One" | null>(null)
  // In one environment the counts are that environment's; a customer that has the report elsewhere does not have it here.
  const have = place ? place.have : (item.data?.item.customers ?? null)
  const lack = place ? place.customers - place.have : (item.data?.missingFrom.length ?? null)
  // A report nobody has yet cannot be updated anywhere. Until a choice is made the form is on the careful one: one customer.
  const nobody = have === 0
  // An item in a pack is for the customers given the pack. "Lack" then counts those, and every customer is more.
  const packs = item.data && !item.data.item.isStandard ? (item.data.item.packs ?? []) : []
  const everyoneLacks = place ? place.customers - place.have : packs.length === 0 ? lack : customers.data && have !== null ? customers.data.length - have : null
  // How many of the customers given the pack lack it is known for the fleet as a whole, not for one environment.
  const givenLack = place ? null : lack
  const target = chosen ?? (nobody ? "One" : "CustomersWithIt")
  const [only, setOnly] = React.useState("")
  // The one customer is typed and matched by name; with hundreds of customers a list to scroll would be no help.
  const one = (customers.data ?? []).find((x) => x.name.toLowerCase() === only.trim().toLowerCase())
  const [first, setFirst] = React.useState("1")
  const [size, setSize] = React.useState("25")
  const [pause, setPause] = React.useState(true)
  const [errors, setErrors] = React.useState<Record<string, string[]>>({})

  const write = useMutation({
    mutationFn: async () => {
      // The name may be typed before the list of customers has arrived: then it is matched once it has.
      const chosenOne =
        one ?? (target === "One" ? (await queryClient.fetchQuery(customersQuery)).find((x) => x.name.toLowerCase() === only.trim().toLowerCase()) : undefined)
      if (target === "One" && !chosenOne) return { errors: { customerId: ["Type the name of one of your customers."] } }
      return createPlan({
        kind: "Rollout",
        onboard: null,
        customerId: target === "One" ? (chosenOne?.id ?? null) : null,
        rollout: {
          releaseId: releaseId ?? null,
          target: target === "One" ? null : target,
          environment: environment ?? null,
          firstWave: whole(first),
          waveSize: whole(size),
          // One customer is one wave: there is nobody to wait for.
          pauseAfterFirstWave: target === "One" ? false : pause,
        },
      })
    },
    onMutate: () => setErrors({}),
    onSuccess: (result) => {
      if ("errors" in result) setErrors(result.errors)
      else void navigate({ to: "/changes/$planId", params: { planId: result.plan.plan.id } })
    },
  })


  return (
    <div className="flex flex-col gap-8 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <Link to="/changes" className="inline-flex items-center gap-1.5 self-start type-ui text-ink-soft hover:text-ink">
        <ArrowLeftIcon aria-hidden className="size-4" />
        Changes
      </Link>

      {releases.isPending ? (
        <Skeleton className="h-72 w-full max-w-3xl" />
      ) : releases.isError ? (
        <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read the releases" className="max-w-3xl">
          The server did not answer. Reload the page to try again.
        </EmptyState>
      ) : !release ? (
        <EmptyState
          icon={SearchXIcon}
          title="Choose a release to roll out"
          className="max-w-3xl"
          action={
            <Link to="/catalog" className="type-ui text-blue underline underline-offset-4 hover:text-blue-deep">
              Open the catalog
            </Link>
          }
        >
          A rollout publishes one release of one report. Open the report in the catalog, upload a release if it has
          none, and start the rollout from there.
        </EmptyState>
      ) : (
        <>
          <header className="flex flex-col gap-1.5">
            <h1 className="type-title">
              Roll out {release.name} {release.version}
            </h1>
            <p className="max-w-[66ch] type-ui text-ink-soft">
              {KIND[release.kind].one}, from {release.fileName}. A few customers get it first; the rest follow in
              waves, and the rollout stops by itself if a wave fails. This writes the plan. Nothing is published until
              the plan is applied.
            </p>
          </header>

          <form
            className="flex max-w-3xl flex-col gap-8"
            noValidate
            onSubmit={(event) => {
              event.preventDefault()
              write.mutate()
            }}
          >
            {plans.data?.locked ? (
              <LockNotice reason={plans.data.lockReason} />
            ) : plans.data?.real ? (
              <LimitNotice limit={plans.data.limit} />
            ) : null}
            {write.isError ? <FormError>{SERVER_UNREACHABLE}</FormError> : null}

            {several ? (
              <fieldset className="flex flex-col gap-3">
                <legend className="mb-3 type-subtitle">Where it goes</legend>
                <div role="radiogroup" aria-label="Where it goes" className="divide-y divide-line border-y border-line">
                  {places.map((option) => {
                    const id = `environment-${option.name}`
                    return (
                      <label key={option.name} htmlFor={id} className="flex min-h-12 cursor-pointer items-center gap-3 py-2.5 hover:bg-mist-soft">
                        <input
                          id={id}
                          type="radio"
                          name="environment"
                          className="ml-1 size-4 accent-ink"
                          checked={environment === option.name}
                          onChange={() => setPlace(option.name)}
                        />
                        <span className="flex flex-wrap items-baseline gap-x-3">
                          <span className="type-ui font-medium text-ink">{option.name}</span>
                          <span className="type-caption text-ink-muted">
                            {option.customers.toLocaleString("en")} {option.customers === 1 ? "customer" : "customers"}
                            {option.onIt > 0 ? `, ${option.onIt.toLocaleString("en")} on this release already` : ""}
                          </span>
                        </span>
                      </label>
                    )
                  })}
                </div>
                {errors.environment ? (
                  <p role="alert" className="type-caption text-critical-fg">
                    {errors.environment[0]}
                  </p>
                ) : (
                  <p className="max-w-[66ch] type-caption text-ink-muted">
                    A release goes to one environment at a time. Once it is out and looked at, promote it to the next
                    from the release's page.
                  </p>
                )}
              </fieldset>
            ) : null}

            {review.data ? (
              <section aria-labelledby="checked" className="flex flex-col gap-3">
                <div className="flex flex-col gap-1">
                  <h2 id="checked" className="type-subtitle">
                    Checked before it goes out
                  </h2>
                  <p className="max-w-[66ch] type-ui text-ink-soft">
                    {checksSummary(review.data.checks)}{" "}
                    <Link
                      to="/catalog/release/$releaseId"
                      params={{ releaseId: release.id }}
                      className="text-blue underline underline-offset-4 hover:text-blue-deep"
                    >
                      See every check and what changed in this release
                    </Link>
                    . None of it stops the rollout.
                  </p>
                </div>
                <ChecksList checks={found} />
              </section>
            ) : null}

            <fieldset className="flex flex-col gap-3">
              <legend className="mb-3 type-subtitle">Who gets it</legend>
              <div role="radiogroup" aria-label="Who gets it" className="divide-y divide-line border-y border-line">
                {(
                  [
                    {
                      value: "CustomersWithIt",
                      label: "Customers that have it",
                      note: nobody
                        ? "No customer has it yet, so there is nothing to update."
                        : have === null
                          ? "An update: their copy is replaced."
                          : `An update for ${have.toLocaleString("en")}: their copy is replaced.`,
                      off: nobody,
                    },
                    {
                      value: "EveryCustomer",
                      label: "Every customer",
                      note:
                        (nobody
                          ? `All ${(everyoneLacks ?? 0).toLocaleString("en")} get it for the first time.`
                          : everyoneLacks === null
                            ? "Those that lack it get it too."
                            : everyoneLacks === 0
                              ? "Nobody lacks it, so this is the same as above."
                              : `The ${everyoneLacks.toLocaleString("en")} that lack it get it too.`) +
                        (packs.length > 0 ? " That includes customers that were not given its pack." : ""),
                      off: false,
                    },
                    // Only an item in a pack has customers that should have it and are not everyone.
                    ...(packs.length > 0
                      ? [
                          {
                            value: "CustomersThatShouldHaveIt",
                            label: `Customers given ${packs.join(" or ")}`,
                            note:
                              givenLack === null
                                ? "An update for those that have it, and the report for those given the pack that lack it."
                                : givenLack === 0
                                  ? "Every customer given the pack has it, so this only updates."
                                  : `An update for those that have it. The ${givenLack.toLocaleString("en")} given the pack that ${givenLack === 1 ? "lacks" : "lack"} it ${givenLack === 1 ? "gets" : "get"} it too.`,
                            off: false,
                          } as const,
                        ]
                      : []),
                    {
                      value: "One",
                      label: "One customer",
                      note: nobody ? "It gets the report first, before anyone else." : "It gets this release whether or not it has the report already.",
                      off: false,
                    },
                  ] as const
                ).map((option) => {
                  const id = `target-${option.value}`
                  return (
                    <label
                      key={option.value}
                      htmlFor={id}
                      className={cn("flex min-h-12 items-center gap-3 py-2.5", option.off ? "cursor-not-allowed" : "cursor-pointer hover:bg-mist-soft")}
                    >
                      <input
                        id={id}
                        type="radio"
                        name="target"
                        className="ml-1 size-4 accent-ink"
                        disabled={option.off}
                        checked={target === option.value}
                        onChange={() => setTarget(option.value)}
                      />
                      <span className="flex flex-wrap items-baseline gap-x-3">
                        <span className={cn("type-ui font-medium", option.off ? "text-ink-muted" : "text-ink")}>{option.label}</span>
                        <span className="type-caption text-ink-muted">
                          {option.note}
                        </span>
                      </span>
                    </label>
                  )
                })}
              </div>
              {target === "One" ? (
                <div className="flex flex-col gap-1.5">
                  <label htmlFor="rollout-customer" className="type-ui font-medium text-ink">
                    Customer
                  </label>
                  <Input
                    id="rollout-customer"
                    list="rollout-customers"
                    value={only}
                    autoComplete="off"
                    spellCheck={false}
                    placeholder="Start typing a customer's name"
                    className="max-w-md"
                    aria-invalid={errors.customerId ? true : undefined}
                    onChange={(event) => setOnly(event.target.value)}
                  />
                  <datalist id="rollout-customers">
                    {(customers.data ?? []).map((x) => (
                      <option key={x.id} value={x.name} />
                    ))}
                  </datalist>
                  {errors.customerId ? <p role="alert" className="type-caption text-critical-fg">{errors.customerId[0]}</p> : null}
                </div>
              ) : null}
              {errors.target ? <p role="alert" className="type-caption text-critical-fg">{errors.target[0]}</p> : null}
              {errors.releaseId ? <p role="alert" className="type-caption text-critical-fg">{errors.releaseId[0]}</p> : null}
            </fieldset>

            <fieldset className={target === "One" ? "hidden" : "flex flex-col gap-5"}>
              <legend className="mb-3 type-subtitle">How it goes out</legend>
              <div className="flex flex-wrap gap-6">
                <Field
                  label="Customers in the first wave"
                  inputMode="numeric"
                  value={first}
                  onChange={(event) => setFirst(event.target.value)}
                  className="w-32"
                  error={errors.firstWave?.[0]}
                  hint="They go alone, before anyone else."
                />
                <Field
                  label="Customers in each later wave"
                  inputMode="numeric"
                  value={size}
                  onChange={(event) => setSize(event.target.value)}
                  className="w-32"
                  error={errors.waveSize?.[0]}
                  hint="In name order."
                />
              </div>
              <label htmlFor="pause" className="flex cursor-pointer items-start gap-3">
                <Checkbox id="pause" className="mt-0.5" checked={pause} onCheckedChange={(on) => setPause(on === true)} />
                <span className="flex flex-col">
                  <span className="type-ui font-medium text-ink">Wait for me after the first wave</span>
                  <span className="max-w-[58ch] type-caption text-ink-muted">
                    The rollout stops once the first customers are done, so you can look at one before the rest get it.
                  </span>
                </span>
              </label>
            </fieldset>

            <div className="flex flex-wrap items-center gap-4">
              <Button type="submit" disabled={write.isPending}>
                Write the plan
              </Button>
              <p className="type-ui text-ink-soft">You will see every step, wave by wave, before anything happens.</p>
            </div>
          </form>
        </>
      )}
    </div>
  )
}
