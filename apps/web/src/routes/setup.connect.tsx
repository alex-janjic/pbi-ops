import type { CreateConnectionRequest } from "@pbi-ops/api-client"
import { Button, Skeleton } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, redirect, useRouter } from "@tanstack/react-router"
import * as React from "react"
import { AuthFrame } from "@/auth/auth-frame"
import { FormError, SERVER_UNREACHABLE } from "@/auth/form-error"
import { PrincipalFields } from "@/fleet/connection"
import { api, azureCliQuery, connectionMethodsQuery, connectionQuery, queryClient, sessionQuery } from "@/lib/api"

export const Route = createFileRoute("/setup/connect")({
  head: () => ({ meta: [{ title: "Connect · PBI-Ops" }] }),
  // add: connect a further tenant beside the ones there are.
  validateSearch: (search: Record<string, unknown>): { add?: boolean } => ({
    add: search.add === true || search.add === "true" ? true : undefined,
  }),
  beforeLoad: async ({ context, search }) => {
    const session = await context.queryClient.ensureQueryData(sessionQuery)
    if (session.setupRequired) throw redirect({ to: "/setup" })
    if (!session.operator) throw redirect({ to: "/sign-in" })

    // Already connected: this step is done, unless a further tenant is being added.
    const connection = await context.queryClient.fetchQuery(connectionQuery)
    if (connection && !search.add) throw redirect({ to: connection.scope.length === 0 ? "/setup/scope" : "/" })
  },
  component: Connect,
})

/** What went wrong, and at which field when the server said so. */
class ConnectError extends Error {
  constructor(
    message: string,
    readonly fields: Record<string, string[]> = {}
  ) {
    super(message)
  }
}

/** Which of the ways of connecting is being tried right now. */
type Way = "AzureCli" | "Simulator" | "ManagedIdentity" | "ServicePrincipal" | "ServicePrincipalTyped"

function Connect() {
  const router = useRouter()
  const { add } = Route.useSearch()
  const [failure, setFailure] = React.useState<string | null>(null)
  const [fields, setFields] = React.useState<Record<string, string[]>>({})
  const [typing, setTyping] = React.useState(false)
  const [principal, setPrincipal] = React.useState({ tenantId: "", clientId: "", clientSecret: "" })
  const azureCli = useQuery(azureCliQuery)
  const methods = useQuery(connectionMethodsQuery)

  const connect = useMutation({
    mutationFn: async ({ body }: { way: Way; body: CreateConnectionRequest }) => {
      const result = await api.POST("/api/connection", { body: add ? { ...body, addTenant: true } : body }).catch(() => null)
      if (!result) throw new ConnectError(SERVER_UNREACHABLE)
      const { data, error, response } = result
      if (data) return data
      const problem = (error ?? {}) as { title?: string; detail?: string; errors?: Record<string, string[]> }
      if (response.status === 409 && !add) throw new ConnectError("This installation is already connected. Open the overview to see it.")
      if (problem.errors) throw new ConnectError("", problem.errors)
      throw new ConnectError([problem.title, problem.detail].filter(Boolean).join(" ") || `The server answered ${response.status}. Try again.`)
    },
    onMutate: () => {
      setFailure(null)
      setFields({})
    },
    onError: (error) => {
      if (error instanceof ConnectError && Object.keys(error.fields).length > 0) setFields(error.fields)
      else setFailure(error.message)
    },
    onSuccess: async (connection) => {
      // A new tenant is worked in from here on: nothing read for another may be shown for it.
      queryClient.removeQueries({ predicate: (query) => query.queryKey[0] !== sessionQuery.queryKey[0] })
      queryClient.setQueryData(connectionQuery.queryKey, connection)
      await router.navigate({ to: "/setup/scope" })
    },
  })

  const connecting = connect.isPending ? connect.variables.way : null
  const cliReady = azureCli.data?.available === true
  const configured = methods.data?.servicePrincipal.configured === true
  const managed = methods.data?.managedIdentity.enabled === true

  return (
    <AuthFrame step="Connect" wide>
      <div className="flex flex-col gap-6">
        <header className="flex flex-col gap-2">
          <h1 className="type-title">{add ? "Connect another tenant" : "Connect Power BI"}</h1>
          <p className="max-w-[58ch] type-ui text-ink-soft">
            {add
              ? "A further Power BI tenant, with its own scope, customers, catalog and plans. The team stays the same, and the tenants there are stay as they are. You choose its scope and import it next."
              : "PBI-Ops reads your workspaces, reports, semantic models and connections. It changes something only when you apply a plan, and in the next step you choose whether it may at all."}
          </p>
        </header>

        {failure ? <FormError>{failure}</FormError> : null}

        <ul className="divide-y divide-line border-y border-line">
          <li className="flex flex-col gap-3 py-5">
            <h2 className="type-subtitle">Your Power BI</h2>

            {azureCli.isPending ? (
              <Skeleton className="h-10 w-full max-w-md" />
            ) : cliReady ? (
              <>
                <p className="max-w-[58ch] type-ui text-ink-soft">
                  The server is signed in to the Azure CLI
                  {azureCli.data?.account ? (
                    <>
                      {" "}
                      as <span className="type-data text-ink">{azureCli.data.account}</span>
                    </>
                  ) : null}
                  . PBI-Ops works with that sign-in's rights. Connecting runs a short check: about five read-only
                  requests.
                </p>
                <Button
                  className="self-start"
                  onClick={() => connect.mutate({ way: "AzureCli", body: { kind: "AzureCli" } })}
                  disabled={connect.isPending}
                >
                  {connecting === "AzureCli" ? "Checking the connection" : "Connect with this sign-in"}
                </Button>
              </>
            ) : (
              <>
                <p className="max-w-[58ch] type-ui text-ink-soft">
                  {azureCli.data?.detail ??
                    "Could not check for an Azure CLI sign-in. Make sure the server is running, then check again."}
                </p>
                <p className="max-w-[58ch] type-ui text-ink-soft">
                  On the machine that runs the server: <code className="type-data text-ink">az login</code>
                </p>
                <Button
                  variant="outline"
                  className="self-start"
                  onClick={() => void azureCli.refetch()}
                  disabled={azureCli.isFetching}
                >
                  {azureCli.isFetching ? "Checking" : "Check again"}
                </Button>
              </>
            )}
          </li>

          <li className="flex flex-col gap-3 py-5">
            <div className="flex flex-col gap-2">
              <h2 className="type-subtitle">A service principal</h2>
              <p className="max-w-[58ch] type-ui text-ink-soft">
                For a server or a container, where nobody is signed in. PBI-Ops works as an application you
                register in Microsoft Entra ID, with only the rights you give it.
              </p>
            </div>

            {configured ? (
              <>
                <p className="max-w-[58ch] type-ui text-ink-soft">
                  This server is set up with one:{" "}
                  <span className="type-data break-all text-ink">{methods.data?.servicePrincipal.clientId}</span>. Its
                  secret stays in the server's configuration and is not stored by PBI-Ops.
                </p>
                <Button
                  variant={cliReady ? "outline" : "default"}
                  className="self-start"
                  onClick={() => connect.mutate({ way: "ServicePrincipal", body: { kind: "ServicePrincipal" } })}
                  disabled={connect.isPending}
                >
                  {connecting === "ServicePrincipal" ? "Checking the connection" : "Connect with this service principal"}
                </Button>
              </>
            ) : null}

            {typing ? (
              <form
                className="flex max-w-md flex-col gap-4"
                noValidate
                onSubmit={(event) => {
                  event.preventDefault()
                  connect.mutate({ way: "ServicePrincipalTyped", body: { kind: "ServicePrincipal", servicePrincipal: principal } })
                }}
              >
                <ol className="flex list-decimal flex-col gap-1.5 pl-5 type-ui text-ink-soft marker:text-ink-muted">
                  <li>In Microsoft Entra ID, register an application and create a client secret for it.</li>
                  <li>
                    In the Fabric admin portal, under tenant settings, allow service principals to call Fabric public
                    APIs and to access read-only admin APIs, for a security group that holds the application.
                  </li>
                  <li>
                    To let it apply changes, also allow service principals to create workspaces, and make the
                    application an admin of the workspaces it should manage. The documentation lists every right.
                  </li>
                  <li>Enter the three values here.</li>
                </ol>
                <PrincipalFields value={principal} onChange={setPrincipal} errors={fields} />
                <div className="flex flex-wrap gap-3">
                  <Button type="submit" variant={cliReady || configured ? "outline" : "default"} disabled={connect.isPending}>
                    {connecting === "ServicePrincipalTyped" ? "Signing in and checking" : "Connect with these values"}
                  </Button>
                  <Button type="button" variant="ghost" onClick={() => setTyping(false)} disabled={connect.isPending}>
                    Not now
                  </Button>
                </div>
              </form>
            ) : (
              <Button variant={configured ? "link" : "outline"} className="self-start" onClick={() => setTyping(true)} disabled={connect.isPending}>
                {configured ? "Enter a different one" : "Enter its details"}
              </Button>
            )}
          </li>

          {managed ? (
            <li className="flex flex-col gap-3 py-5">
              <div className="flex flex-col gap-2">
                <h2 className="type-subtitle">This server's managed identity</h2>
                <p className="max-w-[58ch] type-ui text-ink-soft">
                  The server was told it runs with an identity Azure gives it
                  {methods.data?.managedIdentity.clientId ? (
                    <>
                      : <span className="type-data break-all text-ink">{methods.data.managedIdentity.clientId}</span>
                    </>
                  ) : null}
                  . There is no secret to enter or store. The identity needs the same rights in Power BI as a service
                  principal.
                </p>
              </div>
              <Button
                variant="outline"
                className="self-start"
                onClick={() => connect.mutate({ way: "ManagedIdentity", body: { kind: "ManagedIdentity" } })}
                disabled={connect.isPending}
              >
                {connecting === "ManagedIdentity" ? "Signing in and checking" : "Connect with the managed identity"}
              </Button>
            </li>
          ) : null}

          <li className="flex flex-col gap-3 py-5">
            <div className="flex flex-col gap-2">
              <h2 className="type-subtitle">Demo fleet</h2>
              <p className="max-w-[58ch] type-ui text-ink-soft">
                500 invented customers shaped like a real estate: a workspace each, about 45,000 reports, mostly
                paginated. Nothing leaves this machine, and you can disconnect it at any time.
              </p>
            </div>
            <Button
              variant={cliReady || configured ? "outline" : "default"}
              className="self-start"
              onClick={() => connect.mutate({ way: "Simulator", body: { kind: "Simulator" } })}
              disabled={connect.isPending}
            >
              {connecting === "Simulator" ? "Connecting the demo fleet" : "Explore the demo fleet"}
            </Button>
          </li>
        </ul>
      </div>
    </AuthFrame>
  )
}
