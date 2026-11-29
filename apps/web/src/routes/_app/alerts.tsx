import type { Alert, AlertChannel, AlertTopic } from "@pbi-ops/api-client"
import { Button, Checkbox, EmptyState, Textarea } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, useRouteContext } from "@tanstack/react-router"
import { BellIcon } from "lucide-react"
import * as React from "react"
import { Field } from "@/auth/field"
import { FormError } from "@/auth/form-error"
import { when } from "@/fleet/health"
import { Screen } from "@/fleet/screen"
import { alertDeliveriesQuery, alertsQuery, api, queryClient, type Refusal, refusal } from "@/lib/api"

export const Route = createFileRoute("/_app/alerts")({
  head: () => ({ meta: [{ title: "Alerts · PBI-Ops" }] }),
  component: AlertsScreen,
})

const NOTHING: Refusal = { fields: {}, message: null }

const CHANNELS: { channel: AlertChannel; label: string; note: string }[] = [
  { channel: "Teams", label: "A Teams channel", note: "Posted as a card in the channel." },
  { channel: "Email", label: "People, by email", note: "Sent through the server's mail server." },
]

const refresh = () => queryClient.invalidateQueries({ queryKey: ["alerts"] })

function Messages({ alert }: { alert: Alert }) {
  const view = useQuery(alertDeliveriesQuery(alert.id))
  const deliveries = view.data ?? []
  if (deliveries.length === 0) return <p className="type-caption text-ink-muted">Nothing has been sent yet.</p>

  return (
    <ul className="flex flex-col gap-1">
      {deliveries.slice(0, 5).map((delivery) => (
        <li key={delivery.id} className="flex flex-wrap items-baseline gap-x-3 type-caption">
          <span className="min-w-0 wrap-anywhere text-ink">{delivery.title}</span>
          <span className={delivery.state === "sent" ? "text-healthy-fg" : delivery.state === "given-up" ? "text-critical-fg" : "text-attention-fg"}>
            {delivery.state === "sent"
              ? `Sent ${when(delivery.sentAt)}`
              : delivery.state === "given-up"
                ? `Given up after ${delivery.attempts} attempts`
                : delivery.attempts === 0
                  ? "On its way"
                  : `Failed, next try ${when(delivery.nextAttemptAt)}`}
          </span>
          {delivery.error && delivery.state !== "sent" ? <span className="text-ink-muted">{delivery.error}</span> : null}
        </li>
      ))}
    </ul>
  )
}

/** Adds an alert, or changes one when it is given. */
function AlertForm({ topics, existing, onDone }: { topics: AlertTopic[]; existing?: Alert; onDone?: () => void }) {
  const [name, setName] = React.useState(existing?.name ?? "")
  const [channel, setChannel] = React.useState<AlertChannel>(existing?.channel ?? "Teams")
  const [address, setAddress] = React.useState("")
  const [recipients, setRecipients] = React.useState(existing?.recipients.join("\n") ?? "")
  const [chosen, setChosen] = React.useState<Set<string>>(() => new Set(existing?.topics ?? topics.map((x) => x.key)))
  const [refused, setRefused] = React.useState<Refusal>(NOTHING)
  const prefix = existing ? `alert-${existing.id}` : "alert-new"

  const save = useMutation({
    mutationFn: async () => {
      const body = {
        name,
        channel,
        address: channel === "Teams" && address.trim() ? address.trim() : null,
        recipients: channel === "Email" ? recipients.split(/[\n,;]/).map((x) => x.trim()).filter(Boolean) : null,
        topics: [...chosen],
      }
      const { data, error, response } = existing
        ? await api.PUT("/api/alerts/{id}", { params: { path: { id: existing.id } }, body })
        : await api.POST("/api/alerts", { body })
      return data ?? refusal(error, response.status)
    },
    onMutate: () => setRefused(NOTHING),
    onSuccess: async (result) => {
      if ("fields" in result) return setRefused(result)
      if (!existing) {
        setName("")
        setAddress("")
        setRecipients("")
      }
      await refresh()
      onDone?.()
    },
    onError: () => setRefused({ fields: {}, message: "The server did not answer. Nothing was saved." }),
  })

  return (
    <form
      noValidate
      className="flex flex-col gap-5"
      onSubmit={(event) => {
        event.preventDefault()
        save.mutate()
      }}
    >
      {refused.message ? <FormError>{refused.message}</FormError> : null}
      <div className="max-w-md">
        <Field
          label="Name"
          value={name}
          maxLength={100}
          autoComplete="off"
          onChange={(event) => setName(event.target.value)}
          error={refused.fields.name?.[0]}
          hint="For example the channel it posts to."
        />
      </div>

      {existing ? null : (
        <fieldset className="flex flex-col gap-2">
          <legend className="mb-2 type-ui font-medium text-ink">Where it goes</legend>
          <div role="radiogroup" aria-label="Where it goes" className="divide-y divide-line border-y border-line">
            {CHANNELS.map((option) => {
              const id = `${prefix}-${option.channel}`
              return (
                <label key={option.channel} htmlFor={id} className="flex min-h-12 cursor-pointer items-center gap-3 py-2.5 hover:bg-mist-soft">
                  <input
                    id={id}
                    type="radio"
                    name={`${prefix}-channel`}
                    className="ml-1 size-4 accent-ink"
                    checked={channel === option.channel}
                    onChange={() => setChannel(option.channel)}
                  />
                  <span className="flex flex-wrap items-baseline gap-x-3">
                    <span className="type-ui font-medium text-ink">{option.label}</span>
                    <span className="type-caption text-ink-muted">{option.note}</span>
                  </span>
                </label>
              )
            })}
          </div>
        </fieldset>
      )}

      {channel === "Teams" ? (
        <Field
          label={existing ? "New Teams address" : "Teams address"}
          type="url"
          inputMode="url"
          autoComplete="off"
          spellCheck={false}
          value={address}
          onChange={(event) => setAddress(event.target.value)}
          className="type-data"
          error={refused.fields.address?.[0]}
          hint={
            existing
              ? "Leave it empty to keep the address it has."
              : "In Teams, open the channel's workflows, add “Post to a channel when a webhook request is received”, and paste the address it shows."
          }
        />
      ) : (
        <div className="flex max-w-md flex-col gap-1.5">
          <label htmlFor={`${prefix}-recipients`} className="type-ui font-medium text-ink">
            Email addresses
          </label>
          <Textarea
            id={`${prefix}-recipients`}
            rows={3}
            value={recipients}
            onChange={(event) => setRecipients(event.target.value)}
            aria-invalid={refused.fields.recipients ? true : undefined}
            aria-describedby={`${prefix}-recipients-note`}
            className="type-data"
          />
          {refused.fields.recipients ? (
            <p id={`${prefix}-recipients-note`} role="alert" className="type-caption text-critical-fg">
              {refused.fields.recipients[0]}
            </p>
          ) : (
            <p id={`${prefix}-recipients-note`} className="type-caption text-ink-muted">
              One a line, up to 20. Each person gets it without seeing who else did.
            </p>
          )}
        </div>
      )}

      <fieldset className="flex flex-col gap-3">
        <legend className="mb-1 type-ui font-medium text-ink">Tell it about</legend>
        {topics.map((topic) => {
          const id = `${prefix}-${topic.key}`
          return (
            <label key={topic.key} htmlFor={id} className="flex cursor-pointer items-start gap-3">
              <Checkbox
                id={id}
                className="mt-0.5"
                checked={chosen.has(topic.key)}
                onCheckedChange={(on) =>
                  setChosen((previous) => {
                    const next = new Set(previous)
                    if (on === true) next.add(topic.key)
                    else next.delete(topic.key)
                    return next
                  })
                }
              />
              <span className="flex min-w-0 flex-col">
                <span className="type-ui text-ink">{topic.name}</span>
                <span className="max-w-[62ch] type-caption text-ink-muted">{topic.description}</span>
              </span>
            </label>
          )
        })}
        {refused.fields.topics ? (
          <p role="alert" className="type-caption text-critical-fg">
            {refused.fields.topics[0]}
          </p>
        ) : null}
      </fieldset>

      <div className="flex flex-wrap gap-3">
        <Button type="submit" variant={existing ? "default" : "outline"} disabled={save.isPending}>
          {existing ? "Save the alert" : "Add the alert"}
        </Button>
        {onDone ? (
          <Button type="button" variant="ghost" onClick={onDone}>
            Cancel
          </Button>
        ) : null}
      </div>
    </form>
  )
}

function AlertRow({ alert, topics, canChange }: { alert: Alert; topics: AlertTopic[]; canChange: boolean }) {
  const [editing, setEditing] = React.useState(false)
  const test = useMutation({
    mutationFn: async () => {
      const { response } = await api.POST("/api/alerts/{id}/test", { params: { path: { id: alert.id } } })
      if (!response.ok) throw new Error(`The server answered ${response.status}.`)
    },
    onSuccess: refresh,
  })
  const remove = useMutation({
    mutationFn: async () => {
      const { response } = await api.DELETE("/api/alerts/{id}", { params: { path: { id: alert.id } } })
      if (!response.ok) throw new Error(`The server answered ${response.status}.`)
    },
    onSuccess: refresh,
  })
  const names = topics.filter((x) => alert.topics.includes(x.key)).map((x) => x.name)

  return (
    <li className="flex flex-col gap-3 py-4">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="flex min-w-0 flex-col gap-0.5">
          <span className="type-ui font-medium text-ink">{alert.name}</span>
          <span className="type-caption wrap-anywhere text-ink-soft">
            {alert.channel === "Teams" ? `Teams, through ${alert.where}` : `Email to ${alert.where}`}
          </span>
          <span className="type-caption text-ink-muted">{names.length === topics.length ? "Everything that goes wrong" : names.join(", ")}</span>
        </div>
        {canChange && !editing ? (
          <div className="flex flex-wrap gap-3">
            <Button variant="outline" size="xs" disabled={test.isPending} aria-label={`Send a test to ${alert.name}`} onClick={() => test.mutate()}>
              Send a test
            </Button>
            <Button variant="outline" size="xs" aria-label={`Change ${alert.name}`} onClick={() => setEditing(true)}>
              Change
            </Button>
            <Button variant="outline" size="xs" disabled={remove.isPending} aria-label={`Remove ${alert.name}`} onClick={() => remove.mutate()}>
              Remove
            </Button>
          </div>
        ) : null}
      </div>
      {editing ? (
        <div className="border-l-2 border-line pl-4">
          <AlertForm topics={topics} existing={alert} onDone={() => setEditing(false)} />
        </div>
      ) : (
        <Messages alert={alert} />
      )}
    </li>
  )
}

function AlertsScreen() {
  const { operator } = useRouteContext({ from: "/_app" })
  const canChange = operator.role !== "Viewer"
  const view = useQuery(alertsQuery)
  const data = view.data

  return (
    <Screen
      title="Alerts"
      lead="PBI-Ops tells a Teams channel, or a few people by email, when something goes wrong in the fleet. Each thing is said once, when it is new, and one import or plan sends at most one message per kind."
      state={view.isPending ? "loading" : view.isError ? "error" : "ready"}
    >
      {data ? (
        <>
          {!data.emailReady || !data.linksReady ? (
            <ul className="flex max-w-3xl flex-col gap-1">
              {!data.emailReady ? (
                <li className="type-ui text-ink-soft">
                  No mail server is configured, so email alerts send nothing. Set Email__Smtp__Host and Email__Smtp__From on the server.
                </li>
              ) : null}
              {!data.linksReady ? (
                <li className="type-ui text-ink-soft">
                  Messages carry no link back to PBI-Ops until the server knows its own address. Set PublicUrl on the server.
                </li>
              ) : null}
            </ul>
          ) : null}

          <section aria-labelledby="alerts" className="flex max-w-3xl flex-col gap-3">
            <h2 id="alerts" className="sr-only">
              Alerts
            </h2>
            {data.alerts.length === 0 ? (
              <EmptyState icon={BellIcon} title="No alerts yet">
                {canChange
                  ? "Add the Teams channel your team watches, or the people who should hear when a refresh or a plan fails."
                  : "An operator or owner can add one."}
              </EmptyState>
            ) : (
              <ul className="divide-y divide-line border-y border-line">
                {data.alerts.map((alert) => (
                  <AlertRow key={alert.id} alert={alert} topics={data.topics} canChange={canChange} />
                ))}
              </ul>
            )}
          </section>

          {canChange ? (
            <section aria-labelledby="add-alert" className="flex max-w-3xl flex-col gap-4">
              <h2 id="add-alert" className="type-subtitle">
                Add an alert
              </h2>
              <AlertForm topics={data.topics} />
            </section>
          ) : null}
        </>
      ) : null}
    </Screen>
  )
}
