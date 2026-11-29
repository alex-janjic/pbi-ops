import type { ConnectionTemplate, ConnectionTemplates } from "@pbi-ops/api-client"
import {
  Badge,
  Button,
  Checkbox,
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
  Skeleton,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { useRouteContext } from "@tanstack/react-router"
import { PlusIcon } from "lucide-react"
import * as React from "react"
import { Field } from "@/auth/field"
import { FormError } from "@/auth/form-error"
import { PointsAt } from "@/fleet/screen"
import { connectionTemplatesQuery, FieldError, gatewayChoicesQuery, removeTemplate, saveTemplate, setGateways } from "@/lib/api"

/* -------------------------------- Gateways -------------------------------- */

/**
 * Lets an owner put a gateway in scope that nothing reads through yet. Opening it asks Power BI which
 * gateways the connection can see, so that is done only when someone opens it.
 */
function ChooseGateways({ chosen }: { chosen: string[] }) {
  const [open, setOpen] = React.useState(false)
  const [picked, setPicked] = React.useState<ReadonlySet<string> | null>(null)
  const gateways = useQuery({ ...gatewayChoicesQuery, enabled: open })
  const selected = picked ?? new Set(chosen)

  const save = useMutation({
    mutationFn: () => setGateways([...selected]),
    onSuccess: () => {
      setOpen(false)
      setPicked(null)
    },
  })

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        setOpen(next)
        if (!next) {
          setPicked(null)
          save.reset()
        }
      }}
    >
      <DialogTrigger asChild>
        <Button variant="outline" size="sm">
          Choose gateways
        </Button>
      </DialogTrigger>
      <DialogContent className="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-xl">
        <DialogHeader>
          <DialogTitle>Gateways in scope</DialogTitle>
          <DialogDescription>
            A gateway that a semantic model in scope reads through is in scope already. Choose another to have
            connections made on it. Of what is on a gateway you choose, PBI-Ops stores only the connections named
            after a workspace in scope.
          </DialogDescription>
        </DialogHeader>

        {save.isError ? <FormError>{save.error.message}</FormError> : null}

        {gateways.isPending ? (
          <Skeleton className="h-28 w-full" />
        ) : gateways.isError ? (
          <FormError>Could not read the gateways. The connection did not answer, or its identity may not list gateways.</FormError>
        ) : gateways.data.length === 0 ? (
          <p className="type-ui text-ink-soft">This connection sees no gateway. Give its identity access to one in Power BI, then open this again.</p>
        ) : (
          <ul className="divide-y divide-line border-y border-line">
            {gateways.data.map((gateway) => {
              const id = `gateway-${gateway.id}`
              const fixed = gateway.inUse || !gateway.canCreate
              return (
                <li key={gateway.id}>
                  <label htmlFor={id} className={`flex min-h-12 items-center gap-3 py-2.5 ${fixed ? "" : "cursor-pointer hover:bg-mist-soft"}`}>
                    <Checkbox
                      id={id}
                      className="ml-1"
                      disabled={fixed || save.isPending}
                      checked={gateway.inUse || selected.has(gateway.id)}
                      onCheckedChange={(on) => {
                        const next = new Set(selected)
                        if (on === true) next.add(gateway.id)
                        else next.delete(gateway.id)
                        setPicked(next)
                      }}
                    />
                    <span className="flex min-w-0 flex-1 flex-wrap items-baseline gap-x-3 gap-y-0.5">
                      <span className="type-data break-all text-ink">{gateway.name}</span>
                      <span className="type-caption text-ink-muted">
                        {gateway.inUse
                          ? "In use by models in scope"
                          : gateway.canCreate
                            ? gateway.type
                            : `${gateway.type}: connections cannot be created on it from outside`}
                      </span>
                    </span>
                  </label>
                </li>
              )
            })}
          </ul>
        )}

        <DialogFooter>
          <Button variant="outline" onClick={() => setOpen(false)}>
            Not now
          </Button>
          <Button onClick={() => save.mutate()} disabled={save.isPending || !gateways.data}>
            {save.isPending ? "Saving" : "Save"}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

/* -------------------------------- Templates ------------------------------- */

interface Draft {
  namePattern: string
  type: string
  gatewayId: string
  pathTemplate: string
  privacyLevel: string
}

const PATH_HINT: Record<string, string> = {
  Odbc: "A connection string, for example dsn=Reporting;database={customer:lower}. Never a password: the credential is asked for when a plan is applied.",
}

const DEFAULT_PATH_HINT =
  "A server and a database, as server;database. Write {customer}, {customer:lower} or {customer:upper} where the customer's name goes, for example db.example.com;{customer:lower}."

function TemplateForm({
  data,
  start,
  onDone,
}: {
  data: ConnectionTemplates
  start: Draft
  onDone: () => void
}) {
  const [draft, setDraft] = React.useState(start)
  const [fields, setFields] = React.useState<Record<string, string[]>>({})
  const [failure, setFailure] = React.useState<string | null>(null)
  const set = (key: keyof Draft) => (value: string) => {
    setDraft((previous) => ({ ...previous, [key]: value }))
    // What was wrong with a field is no longer known to be wrong once it is changed.
    setFields(({ [key]: _, ...rest }) => rest)
  }

  const save = useMutation({
    mutationFn: () => saveTemplate({ ...draft, gatewayId: draft.gatewayId || null }),
    onMutate: () => {
      setFields({})
      setFailure(null)
    },
    onError: (error) => {
      if (error instanceof FieldError && Object.keys(error.fields).length > 0) setFields(error.fields)
      else setFailure(error.message)
    },
    onSuccess: onDone,
  })

  const ending = draft.namePattern.trim()

  return (
    <form
      className="flex max-w-xl flex-col gap-4 border-y border-line py-5"
      noValidate
      onSubmit={(event) => {
        event.preventDefault()
        save.mutate()
      }}
    >
      {failure ? <FormError>{failure}</FormError> : null}

      <Field
        label="The connection's name ends with"
        value={draft.namePattern}
        onChange={(event) => set("namePattern")(event.target.value)}
        autoComplete="off"
        spellCheck={false}
        className="type-data"
        placeholder="-Warehouse"
        error={fields.namePattern?.[0]}
        hint={
          <>
            It is named after the customer's workspace:{" "}
            <span className="type-data break-all text-ink">
              {data.exampleWorkspace}
              {ending || "-Warehouse"}
            </span>
          </>
        }
      />

      <div className="flex flex-wrap gap-x-6 gap-y-4">
        <div className="flex min-w-0 flex-col gap-1.5">
          <label htmlFor="template-type" className="type-ui font-medium text-ink">
            Type
          </label>
          <Select value={draft.type} onValueChange={set("type")}>
            <SelectTrigger id="template-type" className="w-full sm:w-52" aria-invalid={fields.type ? true : undefined}>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {data.types.map((type) => (
                <SelectItem key={type} value={type}>
                  {type === "Odbc" ? "ODBC" : type === "Sql" ? "SQL Server" : type === "MySql" ? "MySQL" : "PostgreSQL"}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          {fields.type ? <p role="alert" className="type-caption text-critical-fg">{fields.type[0]}</p> : null}
        </div>

        <div className="flex min-w-0 flex-col gap-1.5">
          <label htmlFor="template-gateway" className="type-ui font-medium text-ink">
            Gateway
          </label>
          <Select value={draft.gatewayId} onValueChange={set("gatewayId")}>
            <SelectTrigger id="template-gateway" className="w-full sm:w-72" aria-invalid={fields.gatewayId ? true : undefined}>
              <SelectValue placeholder="Choose a gateway" />
            </SelectTrigger>
            <SelectContent>
              {data.gateways.map((gateway) => (
                <SelectItem key={gateway.id} value={gateway.id}>
                  {gateway.name}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
          {fields.gatewayId ? <p role="alert" className="type-caption text-critical-fg">{fields.gatewayId[0]}</p> : null}
        </div>
      </div>

      <Field
        label="Points at"
        value={draft.pathTemplate}
        onChange={(event) => set("pathTemplate")(event.target.value)}
        autoComplete="off"
        spellCheck={false}
        className="type-data"
        error={fields.pathTemplate?.[0]}
        hint={PATH_HINT[draft.type] ?? DEFAULT_PATH_HINT}
      />

      <div className="flex min-w-0 flex-col gap-1.5">
        <label htmlFor="template-privacy" className="type-ui font-medium text-ink">
          Privacy level
        </label>
        <Select value={draft.privacyLevel} onValueChange={set("privacyLevel")}>
          <SelectTrigger id="template-privacy" className="w-full sm:w-52">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {data.privacyLevels.map((level) => (
              <SelectItem key={level} value={level}>
                {level}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <p className="max-w-[52ch] type-caption text-ink-muted">
          What Power BI may combine this source with. None is what Power BI itself uses when nothing is said.
        </p>
      </div>

      <div className="flex flex-wrap gap-3">
        <Button type="submit" disabled={save.isPending}>
          {save.isPending ? "Saving" : "Save"}
        </Button>
        <Button type="button" variant="ghost" onClick={onDone} disabled={save.isPending}>
          Not now
        </Button>
      </div>
    </form>
  )
}

function TemplateRow({
  template,
  example,
  canEdit,
  onEdit,
}: {
  template: ConnectionTemplate
  example: string
  canEdit: boolean
  onEdit: () => void
}) {
  const remove = useMutation({ mutationFn: () => removeTemplate(template.namePattern) })

  return (
    <li className="flex flex-col gap-2 py-3.5 sm:flex-row sm:items-start sm:justify-between sm:gap-6">
      <div className="flex min-w-0 flex-col gap-1">
        <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
          <span className="type-data break-all text-ink">
            {example}
            {template.namePattern}
          </span>
          <Badge variant="outline">
            {template.declared
              ? "Written down"
              : `Learned from ${template.customers.toLocaleString("en")} ${template.customers === 1 ? "customer" : "customers"}`}
          </Badge>
        </div>
        <p className="type-ui text-ink-soft">
          {template.type === "Odbc" ? "ODBC" : template.type}
          {template.gateway ? ` on ${template.gateway}` : ""}
          {template.privacyLevel && template.privacyLevel !== "None" ? `, privacy level ${template.privacyLevel}` : ""}
        </p>
        {template.gateway ? null : (
          <p className="type-caption text-attention-fg">
            Its gateway is not in scope, so no connection is made from this. Choose the gateway again, or change this.
          </p>
        )}
        {template.pathTemplate ? (
          <PointsAt value={template.pathTemplate} className="max-w-[60ch]" />
        ) : (
          <p className="type-caption text-ink-muted">Where it points differs too much between customers to learn. It is asked for with each plan.</p>
        )}
        {remove.isError ? <p role="alert" className="type-caption text-critical-fg">{remove.error.message}</p> : null}
      </div>
      {canEdit ? (
        <div className="flex shrink-0 gap-2">
          <Button variant="outline" size="sm" onClick={onEdit} aria-label={`${template.declared ? "Change" : "Write down"} ${template.namePattern}`}>
            {template.declared ? "Change" : "Write it down"}
          </Button>
          {template.declared ? (
            <Button variant="ghost" size="sm" disabled={remove.isPending} onClick={() => remove.mutate()} aria-label={`Remove ${template.namePattern}`}>
              Remove
            </Button>
          ) : null}
        </div>
      ) : null}
    </li>
  )
}

/**
 * How a customer's connections are made. Learned from the fleet where it has customers with connections;
 * written down here where there is nothing to learn from, or where it should be different.
 */
export function ConnectionTemplatesSection() {
  const { operator } = useRouteContext({ from: "/_app" })
  const view = useQuery(connectionTemplatesQuery)
  const [editing, setEditing] = React.useState<Draft | null>(null)
  const data = view.data
  if (!data) return null

  const canEdit = operator.role !== "Viewer"
  const owner = operator.role === "Owner"
  const blank: Draft = { namePattern: "", type: data.types[0] ?? "PostgreSql", gatewayId: data.gateways[0]?.id ?? "", pathTemplate: "", privacyLevel: "None" }
  const chosen = data.gateways.filter((x) => x.chosen).map((x) => x.id)

  return (
    <section aria-labelledby="templates" className="flex max-w-3xl flex-col gap-4">
      <div className="flex flex-col gap-1">
        <h2 id="templates" className="type-subtitle">
          How connections are made
        </h2>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          When a customer is onboarded, its connections are made this way. PBI-Ops learns the way from customers
          that have connections. Where there is none to learn from, or it should be different, write it down. Nothing
          in Power BI changes until a plan is applied.
        </p>
      </div>

      {data.templates.length > 0 ? (
        <ul className="divide-y divide-line border-y border-line">
          {data.templates.map((template) => (
            <TemplateRow
              key={template.namePattern}
              template={template}
              example={data.exampleWorkspace}
              canEdit={canEdit}
              onEdit={() =>
                setEditing({
                  namePattern: template.namePattern,
                  type: data.types.find((x) => x.toLowerCase() === template.type.toLowerCase()) ?? blank.type,
                  gatewayId: template.gateway && template.gatewayId ? template.gatewayId : blank.gatewayId,
                  pathTemplate: template.pathTemplate ?? "",
                  privacyLevel: template.privacyLevel ?? "None",
                })
              }
            />
          ))}
        </ul>
      ) : (
        <p className="border-y border-line py-3 type-ui text-ink-soft">
          Nothing yet. Until something is written down or learned, onboarding a customer makes no connection.
        </p>
      )}

      {editing ? (
        <TemplateForm key={editing.namePattern} data={data} start={editing} onDone={() => setEditing(null)} />
      ) : canEdit ? (
        data.gateways.length > 0 ? (
          <Button variant="outline" className="self-start" onClick={() => setEditing(blank)}>
            <PlusIcon aria-hidden />
            Write down a way
          </Button>
        ) : (
          <p className="max-w-[66ch] type-ui text-ink-soft">
            A connection is made on a gateway, and no gateway is in scope yet.{" "}
            {owner ? "Choose one below first." : "An owner chooses one first."}
          </p>
        )
      ) : null}

      <div className="mt-2 flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
        <h3 className="type-ui font-semibold">Gateways connections can be made on</h3>
        {owner ? <ChooseGateways chosen={chosen} /> : null}
      </div>
      {data.gateways.length === 0 ? (
        <p className="border-y border-line py-3 type-ui text-ink-soft">
          None. A gateway comes into scope when a semantic model in scope reads through it, or when an owner chooses it.
        </p>
      ) : (
        <ul className="divide-y divide-line border-y border-line">
          {data.gateways.map((gateway) => (
            <li key={gateway.id} className="flex min-h-12 flex-wrap items-baseline gap-x-3 gap-y-1 py-2.5">
              <span className="type-data break-all text-ink">{gateway.name}</span>
              <span className="type-caption text-ink-muted">{gateway.chosen ? "Chosen here" : "In use by models in scope"}</span>
            </li>
          ))}
        </ul>
      )}
    </section>
  )
}
