import type { NamingPreview, NamingRule } from "@pbi-ops/api-client"
import { Button, EmptyState, Input, Skeleton } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, redirect, useRouter } from "@tanstack/react-router"
import { PlusIcon, SearchXIcon, XIcon } from "lucide-react"
import * as React from "react"
import { AuthFrame } from "@/auth/auth-frame"
import { FormError, SERVER_UNREACHABLE } from "@/auth/form-error"
import { api, connectionQuery, estateQuery, namingRuleQuery, queryClient, sessionQuery } from "@/lib/api"

export const Route = createFileRoute("/setup/customers")({
  head: () => ({ meta: [{ title: "Customers · PBI-Ops" }] }),
  beforeLoad: async ({ context }) => {
    const session = await context.queryClient.ensureQueryData(sessionQuery)
    if (session.setupRequired) throw redirect({ to: "/setup" })
    if (!session.operator) throw redirect({ to: "/sign-in" })

    const connection = await context.queryClient.fetchQuery(connectionQuery)
    if (!connection) throw redirect({ to: "/setup/connect" })
    if (connection.scope.length === 0) throw redirect({ to: "/setup/scope" })
  },
  component: Customers,
})

interface Draft {
  prefixes: { text: string; environment: string }[]
}

const toDraft = (rule: NamingRule): Draft => ({
  prefixes: (rule.prefixes ?? []).map((x) => ({ text: x.text ?? "", environment: x.environment ?? "" })),
})

/** Rows the operator has started but left empty are simply not part of the rule yet. */
const toRule = (draft: Draft): NamingRule => ({
  prefixes: draft.prefixes.filter((x) => x.text.trim() !== "").map((x) => ({ text: x.text, environment: x.environment.trim() || null })),
})

function Figures({ preview }: { preview: NamingPreview }) {
  const figures = [
    { label: "Workspaces", value: preview.workspaces },
    { label: "Customers", value: preview.customers },
    { label: "Not matched", value: preview.unmatched },
  ]
  return (
    <dl className="flex flex-wrap gap-x-10 gap-y-3" aria-live="polite" aria-label="What this rule gives">
      {figures.map((figure) => (
        <div key={figure.label} className="flex flex-col">
          <dt className="type-caption text-ink-muted">{figure.label}</dt>
          <dd className={figure.label === "Not matched" && figure.value > 0 ? "type-title text-attention-fg" : "type-title"} data-numeric>
            {figure.value.toLocaleString("en")}
          </dd>
        </div>
      ))}
    </dl>
  )
}

/**
 * What onboarding would call a new customer's workspace under the rule as it stands. It is worked out
 * here, from the rule alone, so it answers as the operator types and needs nothing to be imported.
 */
function NewCustomerNames({ rule, first }: { rule: NamingRule; first: boolean }) {
  const [name, setName] = React.useState("Contoso")
  const shown = name.trim() || "Contoso"
  const prefixes = rule.prefixes ?? []
  const starts = prefixes.length > 0 ? prefixes : [{ text: "", environment: null }]

  return (
    <section aria-labelledby="new-names" className="flex flex-col gap-3">
      <h2 id="new-names" className="type-subtitle">
        {first ? "What your first customer's workspaces are called" : "What a new customer's workspaces are called"}
      </h2>
      <div className="flex flex-col gap-1.5">
        <label htmlFor="try-name" className="type-ui font-medium text-ink">
          Try a customer name
        </label>
        <Input
          id="try-name"
          value={name}
          maxLength={100}
          spellCheck={false}
          autoComplete="off"
          className="max-w-xs"
          onChange={(event) => setName(event.target.value)}
        />
      </div>
      <ul aria-label="Workspace names for this customer" aria-live="polite" className="divide-y divide-line border-y border-line">
        {starts.map((start) => (
          <li key={start.text} className="flex flex-wrap items-baseline gap-x-4 gap-y-0.5 py-2.5">
            <span className="type-data break-all text-ink">
              {start.text}
              {shown}
            </span>
            <span className="type-caption text-ink-muted">Workspace{start.environment ? `, ${start.environment}` : ""}</span>
          </li>
        ))}
      </ul>
    </section>
  )
}

function Customers() {
  const router = useRouter()
  const state = useQuery(namingRuleQuery)
  const [draft, setDraft] = React.useState<Draft | null>(null)
  const [preview, setPreview] = React.useState<NamingPreview | null>(null)
  const [failure, setFailure] = React.useState<string | null>(null)

  // Start from the rule in force, or else from the one PBI-Ops proposes. With nothing imported
  // there is nothing to propose from, so the operator is given an empty start to fill in.
  React.useEffect(() => {
    if (state.data && draft === null) {
      const start = toDraft(state.data.confirmed ?? state.data.proposed)
      const blank = state.data.preview.workspaces === 0 && start.prefixes.length === 0
      setDraft(blank ? { ...start, prefixes: [{ text: "", environment: "" }] } : start)
      setPreview(state.data.preview)
    }
  }, [state.data, draft])

  // Every edit is previewed against the imported workspaces, a moment after typing stops. Nothing is stored.
  const rule = React.useMemo(() => (draft ? toRule(draft) : null), [draft])
  const ruleKey = JSON.stringify(rule)
  const edited = React.useRef(false)
  React.useEffect(() => {
    if (!rule || !edited.current) return
    const controller = new AbortController()
    const timer = window.setTimeout(async () => {
      const result = await api.POST("/api/customers/preview", { body: rule, signal: controller.signal }).catch(() => null)
      if (result?.data) setPreview(result.data)
    }, 250)
    return () => {
      window.clearTimeout(timer)
      controller.abort()
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- the rule is compared by its content
  }, [ruleKey])

  const change = (next: Draft) => {
    edited.current = true
    setDraft(next)
  }

  const confirm = useMutation({
    mutationFn: async () => {
      const result = await api.PUT("/api/customers/rule", { body: rule! }).catch(() => null)
      if (!result) throw new Error(SERVER_UNREACHABLE)
      if (result.data) return result.data
      throw new Error(`The server answered ${result.response.status}. Check the rule and try again.`)
    },
    onMutate: () => setFailure(null),
    onError: (error) => setFailure(error.message),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: namingRuleQuery.queryKey })
      await queryClient.invalidateQueries({ queryKey: estateQuery.queryKey })
      await router.navigate({ to: "/" })
    },
  })

  if (state.isError) {
    return (
      <AuthFrame step="Customers" wide>
        <EmptyState icon={SearchXIcon} tone="critical" title="Could not read the workspaces">
          The server did not answer. Reload the page to try again.
        </EmptyState>
      </AuthFrame>
    )
  }

  if (!draft || !preview || !state.data) {
    return (
      <AuthFrame step="Customers" wide>
        <Skeleton className="h-72 w-full" />
      </AuthFrame>
    )
  }

  // Three places to start from: nothing imported, workspaces that share no pattern, or a pattern PBI-Ops found.
  const fromScratch = preview.workspaces === 0
  const nothingDetected =
    !fromScratch && (state.data.proposed.prefixes ?? []).length === 0
  const matchesNothing = !fromScratch && preview.customers === 0

  const isProposal = JSON.stringify(toRule(toDraft(state.data.proposed))) === ruleKey

  return (
    <AuthFrame step="Customers" wide>
      <form
        className="flex flex-col gap-7"
        onSubmit={(event) => {
          event.preventDefault()
          confirm.mutate()
        }}
      >
        <header className="flex flex-col gap-2">
          <h1 className="type-title">{fromScratch ? "Name your workspaces" : "Review your customers"}</h1>
          <p className="max-w-[58ch] type-ui text-ink-soft">
            {fromScratch
              ? "There is no workspace yet to read a pattern from, so you set it. PBI-Ops names every new customer's workspaces by this rule, and tells customers apart by it from then on."
              : nothingDetected
                ? "PBI-Ops found no pattern your workspace names share, so each workspace is read as a customer of its own. If that is wrong, or you are starting fresh, set the start your customers' workspaces have."
                : "PBI-Ops read your workspace names and worked out who your customers are. Check the result, change the rule if it reads names wrongly, then confirm."}
          </p>
        </header>

        {failure ? <FormError>{failure}</FormError> : null}

        {fromScratch ? null : <Figures preview={preview} />}

        <fieldset className="flex flex-col gap-3">
          <legend className="type-subtitle">Workspace names start with</legend>
          <p className="max-w-[58ch] type-ui text-ink-soft">
            {fromScratch
              ? "What comes before the customer in a name, with its separator, for example ACME-PROD-. Add a start for each environment you keep apart. With no start, a workspace is named after the customer alone."
              : "What comes before the customer in a name. With no start, every workspace name is taken whole."}
          </p>
          <ul className="flex flex-col gap-2">
            {draft.prefixes.map((prefix, i) => (
              <li key={i} className="flex items-center gap-2">
                <Input
                  aria-label={`Start ${i + 1}`}
                  value={prefix.text}
                  spellCheck={false}
                  autoComplete="off"
                  className="min-w-0 flex-[3] font-mono"
                  onChange={(event) =>
                    change({ ...draft, prefixes: draft.prefixes.map((x, j) => (j === i ? { ...x, text: event.target.value } : x)) })
                  }
                />
                <Input
                  aria-label={`Environment for start ${i + 1}`}
                  value={prefix.environment}
                  placeholder="Environment"
                  spellCheck={false}
                  autoComplete="off"
                  className="min-w-0 flex-[2]"
                  onChange={(event) =>
                    change({ ...draft, prefixes: draft.prefixes.map((x, j) => (j === i ? { ...x, environment: event.target.value } : x)) })
                  }
                />
                <Button
                  type="button"
                  variant="ghost"
                  size="icon"
                  aria-label={`Remove start ${i + 1}`}
                  onClick={() => change({ ...draft, prefixes: draft.prefixes.filter((_, j) => j !== i) })}
                >
                  <XIcon aria-hidden />
                </Button>
              </li>
            ))}
          </ul>
          <Button
            type="button"
            variant="outline"
            size="sm"
            className="self-start"
            onClick={() => change({ ...draft, prefixes: [...draft.prefixes, { text: "", environment: "" }] })}
          >
            <PlusIcon aria-hidden />
            Add a start
          </Button>
        </fieldset>


        <NewCustomerNames rule={rule!} first={fromScratch} />

        <section aria-labelledby="sample" hidden={fromScratch} className="flex flex-col gap-3">
          <h2 id="sample" className="type-subtitle">
            How names are read
          </h2>
          {preview.sample.length === 0 ? (
            <EmptyState icon={SearchXIcon} tone="attention" title="No workspace follows this rule">
              That is right if you are starting fresh: new customers are named by it, and the workspaces here stay
              imported and belong to no customer. If these workspaces are your customers, check the start above. It
              has to be exactly what their names begin with.
            </EmptyState>
          ) : (
            <dl className="divide-y divide-line border-y border-line">
              {preview.sample.map((customer) => (
                <div key={customer.name} className="grid grid-cols-1 gap-x-6 gap-y-1 py-2.5 sm:grid-cols-[11rem_minmax(0,1fr)]">
                  <dt className="type-ui font-medium text-ink">{customer.name}</dt>
                  <dd className="flex flex-col type-data text-ink-soft">
                    {customer.workspaces.map((workspace) => (
                      <span key={workspace} className="break-all">
                        {workspace}
                      </span>
                    ))}
                  </dd>
                </div>
              ))}
            </dl>
          )}
          {preview.customers > preview.sample.length ? (
            <p className="type-caption text-ink-muted">
              The first {preview.sample.length} of {preview.customers.toLocaleString("en")} customers.
            </p>
          ) : null}
        </section>

        {preview.unmatched > 0 ? (
          <section aria-labelledby="unmatched" className="flex flex-col gap-2">
            <h2 id="unmatched" className="type-subtitle">
              Workspaces that do not match
            </h2>
            <p className="max-w-[58ch] type-ui text-ink-soft">
              These stay imported but belong to no customer. Add a start for them, or leave them out on purpose.
            </p>
            <ul className="flex flex-col type-data text-ink-soft">
              {preview.unmatchedNames.map((name) => (
                <li key={name} className="break-all">
                  {name}
                </li>
              ))}
            </ul>
            {preview.unmatched > preview.unmatchedNames.length ? (
              <p className="type-caption text-ink-muted">
                The first {preview.unmatchedNames.length} of {preview.unmatched.toLocaleString("en")}.
              </p>
            ) : null}
          </section>
        ) : null}

        <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
          <Button type="submit" size="lg" disabled={confirm.isPending}>
            {confirm.isPending
              ? "Confirming"
              : fromScratch
                ? "Use this naming"
                : matchesNothing
                  ? "Use this rule"
                  : preview.customers === 1
                    ? "Confirm 1 customer"
                    : `Confirm ${preview.customers.toLocaleString("en")} customers`}
          </Button>
          {fromScratch ? (
            <p className="type-caption text-ink-muted">Nothing is created by this. You can change it later.</p>
          ) : isProposal ? (
            <p className="type-caption text-ink-muted">
              {nothingDetected ? "With no start, every workspace is a customer." : "This is the rule PBI-Ops proposes."}
            </p>
          ) : (
            <Button
              type="button"
              variant="link"
              onClick={() => {
                edited.current = true
                setDraft(toDraft(state.data.proposed))
              }}
            >
              Use the proposed rule
            </Button>
          )}
        </div>
      </form>
    </AuthFrame>
  )
}
