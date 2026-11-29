import {
  Button,
  Checkbox,
  EmptyState,
  Input,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
  Skeleton,
  Textarea,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useNavigate } from "@tanstack/react-router"
import { ArrowLeftIcon, PlusIcon, ServerOffIcon, SplitIcon, XIcon } from "lucide-react"
import * as React from "react"
import { Field } from "@/auth/field"
import { FormError, SERVER_UNREACHABLE } from "@/auth/form-error"
import { LimitNotice, LockNotice } from "@/fleet/changes"
import { createPlan, planOptionsQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/changes/onboard")({
  head: () => ({ meta: [{ title: "Onboard a customer · PBI-Ops" }] }),
  // A finding that says an expected customer is missing leads here with its name filled in.
  validateSearch: (search: Record<string, unknown>): { name?: string } => ({
    name: typeof search.name === "string" && search.name.trim() !== "" ? search.name.slice(0, 100) : undefined,
  }),
  component: OnboardPage,
})

/** Where a connection would point for this customer, from the shape the fleet's connections share. */
function pathFor(template: string | null | undefined, name: string) {
  if (!template) return ""
  // A shape that does not depend on the name can be shown before one is typed.
  if (name === "") return template.includes("{customer") ? "" : template
  return template
    .replaceAll("{customer:lower}", name.toLowerCase())
    .replaceAll("{customer:upper}", name.toUpperCase())
    .replaceAll("{customer}", name)
}

/** Someone the operator names to be given access: there may be no fleet yet to learn it from. */
interface NamedGrant {
  principal: string
  kind: "User" | "Group" | "App"
  role: string
}

const KINDS: { value: NamedGrant["kind"]; label: string }[] = [
  { value: "User", label: "User" },
  { value: "Group", label: "Group" },
  { value: "App", label: "Application" },
]

const ROLES = ["Admin", "Member", "Contributor", "Viewer"]

function OnboardPage() {
  const navigate = useNavigate()
  const options = useQuery(planOptionsQuery)
  const [name, setName] = React.useState(Route.useSearch().name ?? "")
  const [prefix, setPrefix] = React.useState<string | null>(null)
  const [capacityId, setCapacityId] = React.useState<string | null>(null)
  // Only paths the operator typed are sent; the rest follow the name as it changes.
  const [paths, setPaths] = React.useState<Record<string, string>>({})
  const [errors, setErrors] = React.useState<Record<string, string[]>>({})
  // Null until the operator chooses: the starting point depends on whether this server changes a real estate.
  const [connectionsChosen, setConnectionsChosen] = React.useState<boolean | null>(null)
  const [accessChosen, setAccessChosen] = React.useState<Set<string> | null>(null)
  // Null until the operator touches it: a first customer starts with one row to fill in, any other with none.
  const [namedChosen, setNamedChosen] = React.useState<NamedGrant[] | null>(null)
  const [packs, setPacks] = React.useState<Set<string>>(() => new Set())

  const data = options.data
  // Where changes are limited to workspaces PBI-Ops created, the gateway is out of reach and
  // nobody is given access unless asked: the new workspace starts as closed as it can be.
  const limited = Boolean(data?.limit)
  const grants = data?.grants ?? []
  const withConnections = limited ? false : (connectionsChosen ?? true)
  const access = accessChosen ?? new Set(limited ? [] : grants.map((x) => x.principalId))
  const start = prefix ?? data?.prefixes[0] ?? ""
  const capacity = capacityId ?? data?.capacities[0]?.id ?? null
  const trimmed = name.trim()
  // The first customer has nobody to be set up like: access is stated, and connections cannot be learned yet.
  const first = data?.customers === 0
  const named = namedChosen ?? (first && grants.length === 0 ? [{ principal: "", kind: "User" as const, role: "Admin" }] : [])
  const setNamed = (index: number, change: Partial<NamedGrant>) => setNamedChosen(named.map((x, i) => (i === index ? { ...x, ...change } : x)))

  const write = useMutation({
    mutationFn: () =>
      createPlan({
        kind: "Onboard",
        onboard: {
          name: trimmed,
          prefix: data && data.prefixes.length > 0 ? start : null,
          capacityId: capacity,
          connections: withConnections ? Object.entries(paths).map(([namePattern, path]) => ({ namePattern, path })) : [],
          withConnections,
          access: [...access],
          // A row left empty is simply not part of the plan.
          addAccess: named.filter((x) => x.principal.trim() !== "").map((x) => ({ ...x, principal: x.principal.trim() })),
          packs: [...packs],
        },
        customerId: null,
      }),
    onMutate: () => setErrors({}),
    onSuccess: (result) => {
      if ("errors" in result) setErrors(result.errors)
      else void navigate({ to: "/changes/$planId", params: { planId: result.plan.plan.id } })
    },
  })

  const back = (
    <Link to="/changes" className="inline-flex items-center gap-1.5 self-start type-ui text-ink-soft hover:text-ink">
      <ArrowLeftIcon aria-hidden className="size-4" />
      Changes
    </Link>
  )

  return (
    <div className="flex flex-col gap-8 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      {back}
      <header className="flex flex-col gap-1.5">
        <h1 className="type-title">Onboard a customer</h1>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          {first
            ? "This is your first customer, so there is no fleet to set it up like. Its workspaces are named by your naming rule, it is given the standard reports, and you say who can open it. This writes the plan. Nothing is created until the plan is applied."
            : "A new customer is set up the way the rest of the fleet is: workspaces named by your naming rule, the access most workspaces have, the connections most customers have, and the standard reports. This writes the plan. Nothing is created until the plan is applied."}
        </p>
      </header>

      {options.isPending ? (
        <Skeleton className="h-72 w-full max-w-3xl" />
      ) : options.isError || !data ? (
        <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read how the fleet is set up" className="max-w-3xl">
          The server did not answer. Reload the page to try again.
        </EmptyState>
      ) : !data.namingRuleConfirmed ? (
        <EmptyState
          icon={SplitIcon}
          title="Confirm the naming rule first"
          className="max-w-3xl"
          action={
            <Link to="/setup/customers" className="type-ui text-blue underline underline-offset-4 hover:text-blue-deep">
              Confirm how names map to customers
            </Link>
          }
        >
          A new customer's workspaces are named by the rule that maps workspace names to customers. Until that rule is
          confirmed there is no name to give them.
        </EmptyState>
      ) : (
        <form
          className="flex max-w-3xl flex-col gap-8"
          noValidate
          onSubmit={(event) => {
            event.preventDefault()
            write.mutate()
          }}
        >
          {data.locked ? <LockNotice reason={data.lockReason} /> : data.real ? <LimitNotice limit={data.limit} /> : null}
          {write.isError ? <FormError>{SERVER_UNREACHABLE}</FormError> : null}

          <fieldset className="flex flex-col gap-5">
            <legend className="mb-3 type-subtitle">Who</legend>
            <Field
              label="Customer name"
              value={name}
              onChange={(event) => setName(event.target.value)}
              autoComplete="off"
              spellCheck={false}
              maxLength={100}
              className="max-w-md"
              error={errors.name?.[0]}
              hint="As it should appear in workspace names, for example AlderLogistics."
            />

            {data.prefixes.length > 1 ? (
              <div className="flex flex-col gap-1.5">
                <label htmlFor="start" className="type-ui font-medium text-ink">
                  Workspace names start with
                </label>
                <Select value={start} onValueChange={setPrefix}>
                  <SelectTrigger id="start" className="w-full max-w-md" aria-invalid={errors.prefix ? true : undefined}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {data.prefixes.map((x) => (
                      <SelectItem key={x} value={x}>
                        {x}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
                {errors.prefix ? <p role="alert" className="type-caption text-critical-fg">{errors.prefix[0]}</p> : null}
              </div>
            ) : null}

            {data.capacities.length > 1 ? (
              <div className="flex flex-col gap-1.5">
                <label htmlFor="capacity" className="type-ui font-medium text-ink">
                  Capacity
                </label>
                <Select value={capacity ?? undefined} onValueChange={setCapacityId}>
                  <SelectTrigger id="capacity" className="w-full max-w-md" aria-invalid={errors.capacityId ? true : undefined}>
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {data.capacities.map((x) => (
                      <SelectItem key={x.id} value={x.id}>
                        {x.name}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
                {errors.capacityId ? <p role="alert" className="type-caption text-critical-fg">{errors.capacityId[0]}</p> : null}
              </div>
            ) : null}
          </fieldset>

          <fieldset className="flex flex-col gap-3">
            <legend className="mb-3 type-subtitle">Workspace</legend>
            <ul className="divide-y divide-line border-y border-line">
              <li className="flex min-h-12 items-center gap-3 py-2.5">
                <Checkbox checked disabled aria-label="Workspace, always created" className="ml-1" />
                <span className="flex min-w-0 flex-wrap items-baseline gap-x-3">
                  <span className="type-data break-all text-ink">
                    {start}
                    {trimmed || "…"}
                  </span>
                  <span className="type-caption text-ink-muted">
                    Workspace{data.capacities.length === 1 ? `, on ${data.capacities[0].name}` : ""}
                  </span>
                </span>
              </li>
            </ul>
          </fieldset>

          <fieldset className="flex flex-col gap-3">
            <legend className="mb-3 type-subtitle">Access</legend>
            {grants.length === 0 ? (
              <p className="max-w-[66ch] type-ui text-ink-soft">
                {first
                  ? "There is no workspace yet to learn from who usually has access, so say who can open this customer's workspaces. If you name nobody, only the identity PBI-Ops connects with can open them."
                  : "The fleet has no set of grants that most workspaces share, so none is added unless you name someone."}
              </p>
            ) : (
              <>
                <p className="max-w-[66ch] type-ui text-ink-soft">
                  {limited
                    ? "Most workspaces share these grants. None is given unless you tick it; whoever applies the plan can open the new workspace either way."
                    : "Each new workspace gets the access most workspaces have. Untick anyone this customer should not get."}
                </p>
                <ul className="divide-y divide-line border-y border-line">
                  {grants.map((grant) => {
                    const id = `grant-${grant.principalId}`
                    return (
                      <li key={grant.principalId}>
                        <label htmlFor={id} className="flex min-h-12 cursor-pointer items-center gap-3 py-2.5 hover:bg-mist-soft">
                          <Checkbox
                            id={id}
                            className="ml-1"
                            checked={access.has(grant.principalId)}
                            onCheckedChange={(on) => {
                              const next = new Set(access)
                              if (on === true) next.add(grant.principalId)
                              else next.delete(grant.principalId)
                              setAccessChosen(next)
                            }}
                          />
                          <span className="flex min-w-0 flex-wrap items-baseline gap-x-3">
                            <span className="type-ui font-medium break-all text-ink">{grant.displayName}</span>
                            <span className="type-caption text-ink-muted">
                              {grant.kind === "App" ? "Application" : grant.kind}, {grant.role}
                            </span>
                          </span>
                        </label>
                      </li>
                    )
                  })}
                </ul>
              </>
            )}
            {errors.access ? <p role="alert" className="type-caption text-critical-fg">{errors.access[0]}</p> : null}

            {named.length > 0 ? (
              <ul aria-label="People and groups you name" className="flex flex-col gap-3">
                {named.map((grant, i) => (
                  <li key={i} className="flex flex-wrap items-center gap-2">
                    <Input
                      aria-label={`Who, row ${i + 1}`}
                      value={grant.principal}
                      placeholder={grant.kind === "User" ? "name@example.com" : "Object ID"}
                      spellCheck={false}
                      autoComplete="off"
                      maxLength={200}
                      aria-invalid={errors.addAccess ? true : undefined}
                      className="min-w-0 flex-[1_1_16rem]"
                      onChange={(event) => setNamed(i, { principal: event.target.value })}
                    />
                    <Select value={grant.kind} onValueChange={(kind) => setNamed(i, { kind: kind as NamedGrant["kind"] })}>
                      <SelectTrigger aria-label={`Kind, row ${i + 1}`} className="w-36">
                        <SelectValue />
                      </SelectTrigger>
                      <SelectContent>
                        {KINDS.map((x) => (
                          <SelectItem key={x.value} value={x.value}>
                            {x.label}
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                    <Select value={grant.role} onValueChange={(role) => setNamed(i, { role })}>
                      <SelectTrigger aria-label={`Role, row ${i + 1}`} className="w-36">
                        <SelectValue />
                      </SelectTrigger>
                      <SelectContent>
                        {ROLES.map((x) => (
                          <SelectItem key={x} value={x}>
                            {x}
                          </SelectItem>
                        ))}
                      </SelectContent>
                    </Select>
                    <Button
                      type="button"
                      variant="ghost"
                      size="icon"
                      aria-label={`Remove row ${i + 1}`}
                      onClick={() => setNamedChosen(named.filter((_, j) => j !== i))}
                    >
                      <XIcon aria-hidden />
                    </Button>
                  </li>
                ))}
              </ul>
            ) : null}
            {errors.addAccess ? <p role="alert" className="type-caption text-critical-fg">{errors.addAccess[0]}</p> : null}
            {named.length > 0 ? (
              <p className="max-w-[66ch] type-caption text-ink-muted">
                A user by the email address they sign in with. A group or an application by its object ID, from
                Microsoft Entra. Each is given the role on every workspace this plan creates.
              </p>
            ) : null}
            <Button
              type="button"
              variant="outline"
              size="sm"
              className="self-start"
              onClick={() => setNamedChosen([...named, { principal: "", kind: "User", role: "Admin" }])}
            >
              <PlusIcon aria-hidden />
              {grants.length > 0 || named.length > 0 ? "Name someone else" : "Name a person or group"}
            </Button>
          </fieldset>

          <fieldset className="flex flex-col gap-4">
            <legend className="mb-3 type-subtitle">Connections</legend>
            {limited ? (
              <p className="max-w-[66ch] type-ui text-ink-soft">
                No connection is created. Connections sit on a gateway that other customers share, and that stays
                locked. Reports are published without being pointed at one, so those that read a database show no data yet.
              </p>
            ) : data.connections.length === 0 ? (
              <p className="max-w-[66ch] type-ui text-ink-soft">
                No connection is created.{" "}
                {first
                  ? "There is no customer yet to learn from how connections are made, and none was written down."
                  : "Too few customers have connections named after their workspace to learn how they are made, and none was written down."}{" "}
                Reports are published without being pointed at one, so those that read a database show no data. To
                have connections made with every customer,{" "}
                <Link to="/connections" className="text-blue underline underline-offset-4 hover:text-blue-deep">
                  say how on the Connections screen
                </Link>{" "}
                first.
              </p>
            ) : (
              <>
                <label htmlFor="with-connections" className="flex cursor-pointer items-start gap-3">
                  <Checkbox
                    id="with-connections"
                    className="mt-0.5"
                    checked={withConnections}
                    onCheckedChange={(on) => setConnectionsChosen(on === true)}
                  />
                  <span className="flex flex-col">
                    <span className="type-ui font-medium text-ink">Create this customer's connections</span>
                    <span className="max-w-[58ch] type-caption text-ink-muted">
                      Made the way the Connections screen shows: written down there, or learned from the customers
                      that have them. Without them, reports are published and show no data until they are pointed at
                      a connection.
                    </span>
                  </span>
                </label>
                {withConnections ? (
                  <p className="max-w-[66ch] type-ui text-ink-soft">
                    Change where one points if this customer differs. A connection's credential is asked for when the
                    plan is applied and is never stored.
                  </p>
                ) : null}
                {(withConnections ? data.connections : []).map((connection) => {
                  const id = `path-${connection.namePattern}`
                  const value = paths[connection.namePattern] ?? pathFor(connection.pathTemplate, trimmed)
                  // A part in angle brackets differs for every customer and could not be worked out.
                  const blanks = [...new Set(value.match(/<[a-z][a-z0-9 _-]*>/g) ?? [])]
                  return (
                    <div key={connection.namePattern} className="flex flex-col gap-1.5">
                      <label htmlFor={id} className="flex flex-wrap items-baseline gap-x-3 type-ui font-medium text-ink">
                        <span className="type-data break-all">
                          {start}
                          {trimmed || "…"}
                          {connection.namePattern}
                        </span>
                        <span className="type-caption font-normal text-ink-muted">
                          {connection.type}
                          {connection.gateway ? ` on ${connection.gateway}` : ""}
                        </span>
                      </label>
                      <Textarea
                        id={id}
                        rows={1}
                        value={value}
                        placeholder={connection.pathTemplate ? "Follows the customer name" : "Where it points"}
                        spellCheck={false}
                        autoComplete="off"
                        className="type-data"
                        aria-describedby={blanks.length > 0 ? `${id}-note` : undefined}
                        // It is one value however long: a line break is never part of it.
                        onChange={(event) =>
                          setPaths((previous) => ({ ...previous, [connection.namePattern]: event.target.value.replace(/[\r\n]+/g, "") }))
                        }
                      />
                      {blanks.length > 0 ? (
                        <p id={`${id}-note`} className="type-caption text-ink-muted">
                          Replace {blanks.join(" and ")} with this customer's own. It differs for every customer, so it could not be
                          worked out.
                        </p>
                      ) : null}
                    </div>
                  )
                })}
              </>
            )}
          </fieldset>

          <section aria-labelledby="reports" className="flex flex-col gap-2">
            <h2 id="reports" className="type-subtitle">
              Reports
            </h2>
            {/* Prose, so no tabular figures: they would widen the full stops too. */}
            <p className="max-w-[66ch] type-ui text-ink-soft">
              {data.standardReports === 0 ? (
                <>
                  There are no standard reports yet, so none is published.{" "}
                  <Link to="/catalog" className="text-blue underline underline-offset-4 hover:text-blue-deep">
                    Add them in the catalog
                  </Link>{" "}
                  first if this customer should start with reports.
                </>
              ) : data.standardReports === 1 && data.releasedReports === 1 ? (
                "The 1 standard report is published to the workspace."
              ) : data.releasedReports === data.standardReports
                  ? `All ${data.standardReports.toLocaleString("en")} standard reports are published to the workspace.`
                  : `${data.releasedReports.toLocaleString("en")} of the ${data.standardReports.toLocaleString("en")} standard reports have a release that can be published. The plan lists the ones it leaves out.`}
            </p>

            {(data.packs ?? []).length > 0 ? (
              <fieldset className="mt-2 flex flex-col gap-2">
                <legend className="type-ui font-medium text-ink">Packs this customer is given</legend>
                <ul className="divide-y divide-line border-y border-line">
                  {(data.packs ?? []).map((pack) => {
                    const id = `pack-${pack.id}`
                    return (
                      <li key={pack.id}>
                        <label htmlFor={id} className="flex min-h-12 cursor-pointer items-center gap-3 py-2.5 hover:bg-mist-soft">
                          <Checkbox
                            id={id}
                            className="ml-1"
                            checked={packs.has(pack.id)}
                            onCheckedChange={(on) =>
                              setPacks((previous) => {
                                const next = new Set(previous)
                                if (on === true) next.add(pack.id)
                                else next.delete(pack.id)
                                return next
                              })
                            }
                          />
                          <span className="flex min-w-0 flex-wrap items-baseline gap-x-3">
                            <span className="type-ui break-words text-ink">{pack.name}</span>
                            <span className="type-caption text-ink-muted">
                              {pack.reports === 0
                                ? "Adds no report to the standard ones"
                                : pack.releasedReports === pack.reports
                                  ? `Adds ${pack.reports.toLocaleString("en")} ${pack.reports === 1 ? "report" : "reports"}`
                                  : `Adds ${pack.reports.toLocaleString("en")} ${pack.reports === 1 ? "report" : "reports"}, ${pack.releasedReports.toLocaleString("en")} with a release that can be published`}
                            </span>
                          </span>
                        </label>
                      </li>
                    )
                  })}
                </ul>
                {errors.packs ? (
                  <p role="alert" className="type-caption text-critical-fg">
                    {errors.packs[0]}
                  </p>
                ) : (
                  <p className="max-w-[66ch] type-caption text-ink-muted">
                    Its reports are published with the standard ones, and the customer is recorded as having the pack
                    when the plan is applied.
                  </p>
                )}
              </fieldset>
            ) : null}
          </section>

          <div className="flex flex-wrap items-center gap-4">
            <Button type="submit" disabled={write.isPending}>
              Write the plan
            </Button>
            <p className="type-ui text-ink-soft">You will see every step before anything happens.</p>
          </div>
        </form>
      )}
    </div>
  )
}
