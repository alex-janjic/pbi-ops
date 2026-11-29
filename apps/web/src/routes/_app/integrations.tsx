import type { ApiKey, ApiKeyScope as AnyScope, CreatedApiKey, CreatedWebhook, Webhook } from "@pbi-ops/api-client"
import {
  Button,
  Checkbox,
  EmptyState,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
  Textarea,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useRouteContext } from "@tanstack/react-router"
import { CheckIcon, CopyIcon, KeyRoundIcon, LockIcon, WebhookIcon } from "lucide-react"
import * as React from "react"
import { Field } from "@/auth/field"
import { FormError } from "@/auth/form-error"
import { when } from "@/fleet/health"
import { Screen, Sheet } from "@/fleet/screen"
import { api, apiKeysQuery, expectedCustomersQuery, queryClient, type Refusal, refusal, webhookDeliveriesQuery, webhooksQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/integrations")({
  head: () => ({ meta: [{ title: "Integrations · PBI-Ops" }] }),
  component: IntegrationsScreen,
})

type ApiKeyScope = NonNullable<AnyScope>

const SCOPES: { scope: ApiKeyScope; label: string; can: string }[] = [
  { scope: "Read", label: "Read", can: "Customers, reports and findings, and asking for embed tokens and exports." },
  { scope: "Manage", label: "Read and manage", can: "The same, and also starting imports, saying which customers are expected and which packs each one has, and publishing releases from a pipeline: uploading them, and writing and starting rollouts." },
]

const NOTHING: Refusal = { fields: {}, message: null }

/** A secret, shown the one time it exists outside the system that will use it. */
function ShownOnce({ title, secret, children, onDone }: { title: string; secret: string; children: React.ReactNode; onDone: () => void }) {
  const [copied, setCopied] = React.useState(false)

  return (
    <div role="status" className="flex max-w-3xl flex-col gap-3 rounded-md border border-attention-line bg-attention-bg p-4">
      <div className="flex flex-col gap-1">
        <h3 className="type-ui font-semibold text-ink">{title}</h3>
        <p className="max-w-[62ch] type-ui text-ink-soft">{children}</p>
      </div>
      <code className="block bg-surface p-3 type-data break-all text-ink select-all">{secret}</code>
      <div className="flex flex-wrap gap-3">
        <Button
          variant="outline"
          onClick={() =>
            void navigator.clipboard.writeText(secret).then(
              () => setCopied(true),
              () => setCopied(false)
            )
          }
        >
          {copied ? <CheckIcon aria-hidden /> : <CopyIcon aria-hidden />}
          {copied ? "Copied" : "Copy it"}
        </Button>
        <Button variant="ghost" onClick={onDone}>
          I have stored it
        </Button>
      </div>
    </div>
  )
}

function NewKey({ created, onDone }: { created: CreatedApiKey; onDone: () => void }) {
  return (
    <ShownOnce title={`Copy the key for “${created.key.name}” now`} secret={created.secret} onDone={onDone}>
      This is the only time it is shown. PBI-Ops keeps a fingerprint of it, not the key, so it cannot show it again. If
      it is lost, revoke it and create another.
    </ShownOnce>
  )
}

function KeyRow({ apiKey }: { apiKey: ApiKey }) {
  const revoke = useMutation({
    mutationFn: async () => {
      const { response } = await api.DELETE("/api/keys/{id}", { params: { path: { id: apiKey.id } } })
      if (!response.ok) throw new Error(`The server answered ${response.status}.`)
    },
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ["keys"] }),
  })

  return (
    <TableRow>
      <TableCell>
        <div className="flex flex-col">
          <span className="font-medium text-ink">{apiKey.name}</span>
          <span className="type-data text-ink-muted">{apiKey.prefix}…</span>
        </div>
      </TableCell>
      <TableCell>{SCOPES.find((x) => x.scope === apiKey.scope)?.label ?? apiKey.scope}</TableCell>
      <TableCell className="whitespace-nowrap type-ui text-ink-soft">{apiKey.lastUsedAt ? when(apiKey.lastUsedAt) : "Never"}</TableCell>
      <TableCell>
        <div className="flex flex-col">
          <span className="whitespace-nowrap">{when(apiKey.createdAt)}</span>
          <span className="type-caption break-all text-ink-muted">{apiKey.createdBy}</span>
        </div>
      </TableCell>
      <TableCell className="text-right">
        <Button variant="outline" size="xs" disabled={revoke.isPending} aria-label={`Revoke the key for ${apiKey.name}`} onClick={() => revoke.mutate()}>
          Revoke
        </Button>
      </TableCell>
    </TableRow>
  )
}

/* ---------------------------- Expected customers ---------------------------- */

/** One customer a line: its name, and after a comma the host product's own ID for it, if it has one. */
function parse(text: string) {
  return text
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line !== "")
    .map((line) => {
      const comma = line.indexOf(",")
      return comma < 0 ? { name: line, externalId: null } : { name: line.slice(0, comma).trim(), externalId: line.slice(comma + 1).trim() || null }
    })
}

function ExpectedCustomers({ canEdit }: { canEdit: boolean }) {
  const view = useQuery(expectedCustomersQuery)
  const [text, setText] = React.useState<string | null>(null)
  const [problem, setProblem] = React.useState<string | null>(null)
  const data = view.data
  // Until someone types, the box shows the list as it is stored.
  const stored = (data?.customers ?? []).map((x) => (x.externalId ? `${x.name}, ${x.externalId}` : x.name)).join("\n")
  const value = text ?? stored

  const save = useMutation({
    mutationFn: async () => {
      const { data: saved, error, response } = await api.PUT("/api/expected-customers", { body: { customers: parse(value) } })
      if (saved) return null
      const refused = refusal(error, response.status)
      return refused.fields.customers?.[0] ?? refused.message ?? "The list was not saved."
    },
    onMutate: () => setProblem(null),
    onSuccess: async (result) => {
      setProblem(result)
      if (result) return
      setText(null)
      await Promise.all(["expected-customers", "findings", "customers"].map((key) => queryClient.invalidateQueries({ queryKey: [key] })))
    },
    onError: () => setProblem("The server did not answer. The list was not saved."),
  })

  return (
    <section aria-labelledby="expected" className="flex max-w-3xl flex-col gap-3">
      <div className="flex flex-col gap-1">
        <h2 id="expected" className="type-subtitle">
          Expected customers
        </h2>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          The customers that should exist, as the product that shows the reports knows them. PBI-Ops compares the list
          with what it finds in Power BI: a customer that is expected and not found, or found and not expected, becomes
          a finding. Nothing in Power BI is changed. The product can keep this list up to date itself through the host API,
          and can say there which packs each customer has. Saving the list here leaves everyone's packs as they are.
        </p>
      </div>
      {data && data.customers.length > 0 ? (
        <p className="type-ui text-ink-soft" data-numeric>
          {data.customers.length.toLocaleString("en")} expected.{" "}
          {data.missing === 0 && data.notExpected === 0 ? (
            "They match what is in Power BI."
          ) : (
            <>
              {data.missing.toLocaleString("en")} not found in Power BI, {data.notExpected.toLocaleString("en")} in Power BI and not
              expected.{" "}
              <Link to="/findings" search={{ rule: data.missing > 0 ? "expected-missing" : "not-expected" }} className="text-blue underline underline-offset-4 hover:text-blue-deep">
                See them as findings
              </Link>
            </>
          )}
        </p>
      ) : null}
      {problem ? <FormError>{problem}</FormError> : null}
      <label htmlFor="expected-list" className="type-ui font-medium text-ink">
        One customer a line
      </label>
      <Textarea
        id="expected-list"
        rows={6}
        value={value}
        readOnly={!canEdit}
        spellCheck={false}
        placeholder={"AlderLogistics\nBirchDental, crm-1042"}
        aria-describedby="expected-note"
        className="max-h-72 min-h-36 overflow-y-auto type-data break-normal"
        onChange={(event) => setText(event.target.value)}
      />
      <p id="expected-note" className="type-caption text-ink-muted">
        The name as it appears in workspace names. After a comma, your own ID for the customer, if you want it kept
        alongside. An empty list turns the comparison off.
      </p>
      {canEdit ? (
        <div className="flex flex-wrap items-center gap-3">
          <Button variant="outline" disabled={save.isPending || text === null || text === stored} onClick={() => save.mutate()}>
            Save the list
          </Button>
          {text !== null && text !== stored ? (
            <Button variant="ghost" onClick={() => setText(null)}>
              Undo my changes
            </Button>
          ) : null}
        </div>
      ) : null}
    </section>
  )
}

/* --------------------------------- Webhooks --------------------------------- */

const EVENT: Record<string, string> = {
  "import.finished": "An import finished",
  "plan.finished": "A plan stopped: done, failed, paused or cancelled",
  "finding.opened": "A finding opened",
  "finding.resolved": "A finding was resolved",
  "customer.added": "A customer appeared",
  "customer.removed": "A customer went",
}

function Deliveries({ webhook }: { webhook: Webhook }) {
  const view = useQuery(webhookDeliveriesQuery(webhook.id))
  const deliveries = view.data ?? []
  if (deliveries.length === 0) return <p className="type-caption text-ink-muted">Nothing has been sent to it yet.</p>

  return (
    <ul className="flex flex-col gap-1">
      {deliveries.slice(0, 5).map((delivery) => (
        <li key={delivery.id} className="flex flex-wrap items-baseline gap-x-3 type-caption">
          <span className="type-data text-ink">{delivery.event}</span>
          <span className={delivery.state === "delivered" ? "text-healthy-fg" : delivery.state === "given-up" ? "text-critical-fg" : "text-attention-fg"}>
            {delivery.state === "delivered"
              ? `Delivered ${when(delivery.deliveredAt)}`
              : delivery.state === "given-up"
                ? `Given up after ${delivery.attempts} attempts`
                : delivery.attempts === 0
                  ? "On its way"
                  : `Failed, next try ${when(delivery.nextAttemptAt)}`}
          </span>
          {delivery.error ? <span className="text-ink-muted">{delivery.error}</span> : null}
        </li>
      ))}
    </ul>
  )
}

function WebhookRow({ webhook }: { webhook: Webhook }) {
  const refresh = () => queryClient.invalidateQueries({ queryKey: ["webhooks"] })
  const test = useMutation({
    mutationFn: async () => {
      const { response } = await api.POST("/api/webhooks/{id}/test", { params: { path: { id: webhook.id } } })
      if (!response.ok) throw new Error(`The server answered ${response.status}.`)
    },
    onSuccess: refresh,
  })
  const remove = useMutation({
    mutationFn: async () => {
      const { response } = await api.DELETE("/api/webhooks/{id}", { params: { path: { id: webhook.id } } })
      if (!response.ok) throw new Error(`The server answered ${response.status}.`)
    },
    onSuccess: refresh,
  })

  return (
    <li className="flex flex-col gap-2 py-4">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="flex min-w-0 flex-col gap-0.5">
          <span className="type-data break-all text-ink">{webhook.url}</span>
          <span className="type-caption text-ink-muted">{webhook.events.length === Object.keys(EVENT).length ? "Every event" : webhook.events.join(", ")}</span>
        </div>
        <div className="flex gap-3">
          <Button variant="outline" size="xs" disabled={test.isPending} aria-label={`Send a test to ${webhook.url}`} onClick={() => test.mutate()}>
            Send a test
          </Button>
          <Button variant="outline" size="xs" disabled={remove.isPending} aria-label={`Remove the webhook to ${webhook.url}`} onClick={() => remove.mutate()}>
            Remove
          </Button>
        </div>
      </div>
      <Deliveries webhook={webhook} />
    </li>
  )
}

function Webhooks() {
  const view = useQuery(webhooksQuery)
  const [url, setUrl] = React.useState("")
  const [events, setEvents] = React.useState<Set<string>>(() => new Set())
  const [refused, setRefused] = React.useState<Refusal>(NOTHING)
  const [created, setCreated] = React.useState<CreatedWebhook | null>(null)
  const data = view.data

  const add = useMutation({
    mutationFn: async () => {
      const { data: made, error, response } = await api.POST("/api/webhooks", { body: { url, events: [...events] } })
      return made ?? refusal(error, response.status)
    },
    onMutate: () => setRefused(NOTHING),
    onSuccess: async (result) => {
      if ("fields" in result) return setRefused(result)
      setCreated(result)
      setUrl("")
      setEvents(new Set())
      await queryClient.invalidateQueries({ queryKey: ["webhooks"] })
    },
    onError: () => setRefused({ fields: {}, message: "The server did not answer. Nothing was added." }),
  })

  if (!data) return null

  return (
    <section aria-labelledby="webhooks" className="flex max-w-3xl flex-col gap-4">
      <div className="flex flex-col gap-1">
        <h2 id="webhooks" className="type-subtitle">
          Webhooks
        </h2>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          PBI-Ops can tell another system when something happens, by sending it a signed message. A message that does
          not get through is tried again over about fifteen hours, then given up.
        </p>
      </div>

      {created ? (
        <ShownOnce title="Copy the signing secret now" secret={created.secret} onDone={() => setCreated(null)}>
          Every message to {created.webhook.url} is signed with it. The receiver checks the X-PbiOps-Signature header:
          HMAC-SHA256 over the X-PbiOps-Timestamp header, a dot, and the body. This is the only time the secret is shown.
        </ShownOnce>
      ) : null}

      {data.webhooks.length === 0 ? (
        <EmptyState icon={WebhookIcon} title="No webhooks yet">
          Add the address of a system that should hear about imports, plans, findings or customers.
        </EmptyState>
      ) : (
        <ul className="divide-y divide-line border-y border-line">
          {data.webhooks.map((webhook) => (
            <WebhookRow key={webhook.id} webhook={webhook} />
          ))}
        </ul>
      )}

      <form
        noValidate
        className="flex flex-col gap-4"
        onSubmit={(event) => {
          event.preventDefault()
          add.mutate()
        }}
      >
        <h3 className="type-ui font-semibold text-ink">Add a webhook</h3>
        {refused.message ? <FormError>{refused.message}</FormError> : null}
        <Field
          label="Address"
          type="url"
          inputMode="url"
          autoComplete="off"
          spellCheck={false}
          value={url}
          onChange={(event) => setUrl(event.target.value)}
          className="type-data"
          error={refused.fields.url?.[0]}
          hint="An https address the server can reach."
        />
        <fieldset className="flex flex-col gap-2">
          <legend className="mb-1 type-ui font-medium text-ink">Tell it when</legend>
          {data.events.map((name) => {
            const id = `event-${name}`
            return (
              <label key={name} htmlFor={id} className="flex cursor-pointer items-center gap-3">
                <Checkbox
                  id={id}
                  checked={events.has(name)}
                  onCheckedChange={(on) =>
                    setEvents((previous) => {
                      const next = new Set(previous)
                      if (on === true) next.add(name)
                      else next.delete(name)
                      return next
                    })
                  }
                />
                <span className="type-ui text-ink">{EVENT[name] ?? name}</span>
                <span className="type-data text-ink-muted">{name}</span>
              </label>
            )
          })}
          <p className="type-caption text-ink-muted">Tick none to be told about all of them.</p>
          {refused.fields.events ? <p role="alert" className="type-caption text-critical-fg">{refused.fields.events[0]}</p> : null}
        </fieldset>
        <Button type="submit" variant="outline" className="self-start" disabled={add.isPending}>
          Add the webhook
        </Button>
      </form>
    </section>
  )
}

function IntegrationsScreen() {
  const { operator } = useRouteContext({ from: "/_app" })
  const owner = operator.role === "Owner"
  const view = useQuery({ ...apiKeysQuery, enabled: owner })
  const [name, setName] = React.useState("")
  const [scope, setScope] = React.useState<ApiKeyScope>("Read")
  const [refused, setRefused] = React.useState<Refusal>(NOTHING)
  const [created, setCreated] = React.useState<CreatedApiKey | null>(null)

  const create = useMutation({
    mutationFn: async () => {
      const { data, error, response } = await api.POST("/api/keys", { body: { name, scope } })
      return data ?? refusal(error, response.status)
    },
    onMutate: () => setRefused(NOTHING),
    onSuccess: async (result) => {
      if ("fields" in result) return setRefused(result)
      setCreated(result)
      setName("")
      await queryClient.invalidateQueries({ queryKey: ["keys"] })
    },
    onError: () => setRefused({ fields: {}, message: "The server did not answer. No key was created." }),
  })

  const keys = view.data ?? []
  const origin = typeof window === "undefined" ? "" : window.location.origin

  return (
    <Screen
      title="Integrations"
      lead="How other systems use PBI-Ops: the product that shows the reports, a pipeline, the command line. They call the host API under /api/v1 with a key, and can do only what the key allows."
      state={owner && view.isPending ? "loading" : owner && view.isError ? "error" : "ready"}
    >
      <ExpectedCustomers canEdit={operator.role !== "Viewer"} />

      {!owner ? (
        <EmptyState icon={LockIcon} title="Keys and webhooks are managed by owners" className="max-w-3xl">
          A key lets another system read this installation, and a webhook sends what happens here to another system, so
          only an owner sets them up.
        </EmptyState>
      ) : (
        <>
          <section aria-labelledby="keys" className="flex max-w-5xl flex-col gap-3">
            <h2 id="keys" className="type-subtitle">
              API keys
            </h2>
            {created ? <NewKey created={created} onDone={() => setCreated(null)} /> : null}
            {keys.length === 0 ? (
              <EmptyState icon={KeyRoundIcon} title="No keys yet" className="max-w-3xl">
                Create one for each system that calls PBI-Ops, so each can be revoked on its own and the audit log
                says which of them asked for what.
              </EmptyState>
            ) : (
              <Sheet>
                <Table>
                  <TableHeader>
                    <TableRow>
                      <TableHead>Key</TableHead>
                      <TableHead>May</TableHead>
                      <TableHead>Last used</TableHead>
                      <TableHead>Created</TableHead>
                      <TableHead>
                        <span className="sr-only">Actions</span>
                      </TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    {keys.map((key) => (
                      <KeyRow key={key.id} apiKey={key} />
                    ))}
                  </TableBody>
                </Table>
              </Sheet>
            )}
          </section>

          <section aria-labelledby="create" className="flex flex-col gap-3">
            <h2 id="create" className="type-subtitle">
              Create a key
            </h2>
            <form
              noValidate
              className="flex max-w-md flex-col gap-4"
              onSubmit={(event) => {
                event.preventDefault()
                create.mutate()
              }}
            >
              {refused.message ? <FormError>{refused.message}</FormError> : null}
              <Field
                label="What it is for"
                value={name}
                maxLength={100}
                autoComplete="off"
                onChange={(event) => setName(event.target.value)}
                error={refused.fields.name?.[0]}
                hint="For example the name of the system that will use it."
              />
              <div className="flex flex-col gap-1.5">
                <label htmlFor="key-scope" className="type-ui font-medium text-ink">
                  What it may do
                </label>
                <Select value={scope} onValueChange={(value) => setScope(value as ApiKeyScope)}>
                  <SelectTrigger id="key-scope" className="w-full">
                    <SelectValue />
                  </SelectTrigger>
                  <SelectContent>
                    {SCOPES.map((x) => (
                      <SelectItem key={x.scope} value={x.scope}>
                        {x.label}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
                <p className="type-caption text-ink-muted">{SCOPES.find((x) => x.scope === scope)?.can}</p>
              </div>
              <Button type="submit" className="self-start" disabled={create.isPending}>
                Create the key
              </Button>
            </form>
          </section>

          <Webhooks />

          <section aria-labelledby="calling" className="flex max-w-3xl flex-col gap-3">
            <h2 id="calling" className="type-subtitle">
              Calling the host API
            </h2>
            <p className="max-w-[66ch] type-ui text-ink-soft">
              Send the key as a bearer token. A customer is named by its key, which is its name in lower case. The full
              contract is in the server's OpenAPI document, under the Host API tag.
            </p>
            <pre className="overflow-x-auto bg-mist p-3 type-data text-ink">
              {`curl -H "Authorization: Bearer $PBIOPS_KEY" \\\n  ${origin}/api/v1/customers`}
            </pre>
            <p className="max-w-[66ch] type-ui text-ink-soft">
              Embed tokens and exports are requests that make Power BI do something, so they go with changes: on a
              connection set to read-only they answer 423. Reading customers, reports, findings and report parameters is not.
            </p>
          </section>
        </>
      )}
    </Screen>
  )
}
