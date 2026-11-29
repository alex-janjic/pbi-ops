import type { Connection, ConnectionMode, CreateConnectionRequest } from "@pbi-ops/api-client"
import { Button, cn, Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle, DialogTrigger } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import * as React from "react"
import { Field } from "@/auth/field"
import { FormError, SERVER_UNREACHABLE } from "@/auth/form-error"
import { PasswordField } from "@/auth/password-field"
import { api, azureCliQuery, connectionMethodsQuery, connectionQuery, queryClient } from "@/lib/api"

/* ---------------------------------- Mode ---------------------------------- */

/** What PBI-Ops may do through a connection, widest first: the order they are offered in. */
export const MODES: { value: ConnectionMode; label: string; says: string }[] = [
  {
    value: "ReadWrite",
    label: "Read and change",
    says: "PBI-Ops can change what is in the capacities in scope: workspaces, reports, access and connections. Only through a plan that you read first and apply yourself.",
  },
  {
    value: "ManagedOnly",
    label: "Change only what PBI-Ops creates",
    says: "PBI-Ops can create workspaces and work in those. Everything that is there already is refused, and so is every gateway.",
  },
  {
    value: "ReadOnly",
    label: "Read only",
    says: "PBI-Ops imports and reports. Plans can be written and read, not applied. Embed tokens and exports are off.",
  },
]

/** One sentence for where a connection's mode is only stated, not chosen. */
export const MODE_SUMMARY: Record<ConnectionMode, string> = {
  ReadWrite: "Can change what is in scope, by applying a plan.",
  ManagedOnly: "Changes only workspaces PBI-Ops created.",
  ReadOnly: "Read-only.",
}

export function ModeChoice({
  value,
  onChange,
  disabled,
  name = "mode",
}: {
  value: ConnectionMode
  onChange: (mode: ConnectionMode) => void
  disabled?: boolean
  name?: string
}) {
  const group = React.useId()
  return (
    <ul className="divide-y divide-line border-y border-line">
      {MODES.map((mode) => {
        const id = `${group}-${mode.value}`
        return (
          <li key={mode.value}>
            <label
              htmlFor={id}
              className={cn(
                "flex min-h-14 items-start gap-3 py-3 transition-colors duration-(--dur-instant)",
                disabled ? "cursor-not-allowed" : "cursor-pointer hover:bg-mist-soft"
              )}
            >
              <input
                id={id}
                type="radio"
                name={name}
                className="mt-1 ml-1 size-4 shrink-0 accent-ink"
                disabled={disabled}
                checked={value === mode.value}
                onChange={() => onChange(mode.value)}
              />
              <span className="flex min-w-0 flex-col gap-0.5">
                <span className="type-ui font-medium text-ink">{mode.label}</span>
                <span className="max-w-[62ch] type-ui text-ink-soft">{mode.says}</span>
              </span>
            </label>
          </li>
        )
      })}
    </ul>
  )
}

/** Stores the mode. Throws a sentence for the operator when it could not be stored. */
export async function saveMode(mode: ConnectionMode): Promise<Connection> {
  const result = await api.PUT("/api/connection/mode", { body: { mode } }).catch(() => null)
  if (!result) throw new Error(SERVER_UNREACHABLE)
  const { data, error, response } = result
  if (data) return data
  const problem = (error ?? {}) as { title?: string; detail?: string }
  if (response.status === 403) throw new Error("Only an owner can change what PBI-Ops may do.")
  throw new Error([problem.title, problem.detail].filter(Boolean).join(" ") || `The server answered ${response.status}. Try again.`)
}

/** Whether each import reads Power BI's activity log for how often reports are opened. */
export async function saveUsageReading(read: boolean): Promise<Connection> {
  const result = await api.PUT("/api/connection/usage", { body: { read } }).catch(() => null)
  if (!result) throw new Error(SERVER_UNREACHABLE)
  const { data, error, response } = result
  if (data) return data
  const problem = (error ?? {}) as { title?: string; detail?: string }
  if (response.status === 403) throw new Error("Only an owner can change this.")
  throw new Error([problem.title, problem.detail].filter(Boolean).join(" ") || `The server answered ${response.status}. Try again.`)
}

/* --------------------------------- Sign-in -------------------------------- */

export interface Principal {
  tenantId: string
  clientId: string
  clientSecret: string
}

/** The three values that name a service principal, as typed. */
export function PrincipalFields({
  value,
  onChange,
  errors,
}: {
  value: Principal
  onChange: (next: Principal) => void
  errors: Record<string, string[]>
}) {
  const set = (key: keyof Principal) => (event: React.ChangeEvent<HTMLInputElement>) => onChange({ ...value, [key]: event.target.value })
  return (
    <>
      <Field
        label="Directory (tenant) ID"
        value={value.tenantId}
        onChange={set("tenantId")}
        autoComplete="off"
        spellCheck={false}
        className="type-data"
        error={errors.tenantId?.[0]}
      />
      <Field
        label="Application (client) ID"
        value={value.clientId}
        onChange={set("clientId")}
        autoComplete="off"
        spellCheck={false}
        className="type-data"
        error={errors.clientId?.[0]}
      />
      <PasswordField
        label="Client secret"
        value={value.clientSecret}
        onChange={set("clientSecret")}
        autoComplete="off"
        error={errors.clientSecret?.[0]}
        hint="The secret's value, not its ID. It is stored encrypted and never shown again. To keep it out of the database, give it to the server as PowerBi__ServicePrincipal__ClientSecret instead."
      />
    </>
  )
}

/** Who a connection signs in as, in a few words. */
export function identityOf(connection: Connection): string {
  if (connection.kind === "ServicePrincipal") return `Service principal ${connection.account ?? ""}`.trim()
  if (connection.kind === "ManagedIdentity") return "The server's managed identity"
  if (connection.kind === "Simulator") return "Simulated data"
  return connection.account ? `Signed in as ${connection.account}` : "The server's Azure CLI sign-in"
}

class SignInError extends Error {
  constructor(
    message: string,
    readonly fields: Record<string, string[]> = {}
  ) {
    super(message)
  }
}

/**
 * Lets an owner point a connected installation at another identity of the same tenant, or give it a
 * new secret, without disconnecting: everything imported, the scope and the rules stay.
 */
export function ChangeSignIn({ connection }: { connection: Connection }) {
  const [open, setOpen] = React.useState(false)
  const [failure, setFailure] = React.useState<string | null>(null)
  const [fields, setFields] = React.useState<Record<string, string[]>>({})
  const [principal, setPrincipal] = React.useState<Principal>({ tenantId: "", clientId: "", clientSecret: "" })
  // Asked only once the dialog is open: looking for an Azure CLI sign-in starts a process on the server.
  const azureCli = useQuery({ ...azureCliQuery, enabled: open })
  const methods = useQuery({ ...connectionMethodsQuery, enabled: open })

  const change = useMutation({
    mutationFn: async (body: CreateConnectionRequest) => {
      const result = await api.PUT("/api/connection/sign-in", { body }).catch(() => null)
      if (!result) throw new SignInError(SERVER_UNREACHABLE)
      const { data, error, response } = result
      if (data) return data
      const problem = (error ?? {}) as { title?: string; detail?: string; errors?: Record<string, string[]> }
      if (problem.errors) throw new SignInError("", problem.errors)
      if (response.status === 403) throw new SignInError("Only an owner can change how PBI-Ops signs in.")
      throw new SignInError([problem.title, problem.detail].filter(Boolean).join(" ") || `The server answered ${response.status}. Try again.`)
    },
    onMutate: () => {
      setFailure(null)
      setFields({})
    },
    onError: (error) => {
      if (error instanceof SignInError && Object.keys(error.fields).length > 0) setFields(error.fields)
      else setFailure(error.message)
    },
    onSuccess: (updated) => {
      queryClient.setQueryData(connectionQuery.queryKey, updated)
      setPrincipal({ tenantId: "", clientId: "", clientSecret: "" })
      setOpen(false)
    },
  })

  const cli = azureCli.data?.available === true && connection.kind !== "AzureCli"
  const configured = methods.data?.servicePrincipal.configured === true
  const managed = methods.data?.managedIdentity.enabled === true && connection.kind !== "ManagedIdentity"

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        setOpen(next)
        if (!next) {
          setFailure(null)
          setFields({})
        }
      }}
    >
      <DialogTrigger asChild>
        <Button variant="outline" size="sm">
          Change sign-in
        </Button>
      </DialogTrigger>
      <DialogContent className="max-h-[calc(100dvh-2rem)] overflow-y-auto sm:max-w-xl">
        <DialogHeader>
          <DialogTitle>Change how PBI-Ops signs in</DialogTitle>
          <DialogDescription>
            To the same tenant, as another identity or with a new secret. Everything imported, the scope and your rules
            stay. The new identity is checked first: it must sign in and see every capacity in scope.
          </DialogDescription>
        </DialogHeader>

        {failure ? <FormError>{failure}</FormError> : null}

        <form
          className="flex flex-col gap-4"
          noValidate
          onSubmit={(event) => {
            event.preventDefault()
            change.mutate({ kind: "ServicePrincipal", servicePrincipal: principal })
          }}
        >
          <div className="flex flex-col gap-1">
            <h3 className="type-ui font-semibold text-ink">A service principal</h3>
            <p className="type-ui text-ink-soft">
              An application registered in Microsoft Entra ID. Power BI asks for one for embed tokens of paginated
              reports, and it is the right identity for a server nobody is signed in to.
            </p>
          </div>
          <PrincipalFields value={principal} onChange={setPrincipal} errors={fields} />
          <DialogFooter className="flex-wrap sm:justify-start">
            <Button type="submit" disabled={change.isPending}>
              {change.isPending ? "Signing in and checking" : "Sign in as this service principal"}
            </Button>
          </DialogFooter>
        </form>

        {configured || cli || managed ? (
          <div className="flex flex-col gap-3 border-t border-line pt-4">
            <h3 className="type-ui font-semibold text-ink">Or one this server already has</h3>
            <div className="flex flex-wrap gap-3">
              {configured ? (
                <Button variant="outline" disabled={change.isPending} onClick={() => change.mutate({ kind: "ServicePrincipal" })}>
                  The configured service principal
                </Button>
              ) : null}
              {managed ? (
                <Button variant="outline" disabled={change.isPending} onClick={() => change.mutate({ kind: "ManagedIdentity" })}>
                  The managed identity
                </Button>
              ) : null}
              {cli ? (
                <Button variant="outline" disabled={change.isPending} onClick={() => change.mutate({ kind: "AzureCli" })}>
                  The Azure CLI sign-in{azureCli.data?.account ? ` (${azureCli.data.account})` : ""}
                </Button>
              ) : null}
            </div>
          </div>
        ) : null}
      </DialogContent>
    </Dialog>
  )
}
