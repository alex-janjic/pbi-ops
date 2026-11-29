import {
  type AlertDelivery,
  type AlertList,
  type ApiKey,
  type Audit,
  type Binding,
  type Capacity,
  type Catalog,
  type CatalogItemDetail,
  type CatalogKind,
  type Connection,
  type ConnectionTemplates,
  type CreatePlanRequest,
  type CustomerDetail,
  type CustomerSummary,
  type Environments,
  type EstateSummary,
  type ExpectedCustomers,
  type Findings,
  type FleetAccess,
  type FleetConnections,
  type FleetRefresh,
  type GatewayChoice,
  createFleetClient,
  type Installation,
  type NamingRuleState,
  type PackDetail,
  type Packs,
  type Plan,
  type PlanList,
  type PlanOptions,
  type PlanRights,
  type Receipt,
  type Release,
  type ReleaseDetail,
  type ReleaseList,
  type RequestOutcome,
  type Session,
  type Status,
  type SyncRun,
  type Team,
  type WebhookDelivery,
  type WebhookList,
  type WorkspaceCell,
  type FleetSubscriptions,
  type FleetUsage,
  type CustomerUsage,
  type Promotion,
  type Tenant,
} from "@pbi-ops/api-client"
import { toast } from "@pbi-ops/ui"
import { QueryClient, queryOptions, useQuery } from "@tanstack/react-query"

export const queryClient = new QueryClient()

export const api = createFleetClient()

/* -------------------------------- Session --------------------------------- */

export const sessionQuery = queryOptions({
  queryKey: ["session"],
  queryFn: async ({ signal }): Promise<Session> => {
    const { data, response } = await api.GET("/api/session", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  staleTime: 30_000,
  retry: false,
})

/** Called when the server says the session is gone, so the app can go back to sign-in. */
let onSessionLost: () => void = () => {}
export function setSessionLostHandler(handler: () => void) {
  onSessionLost = handler
}

api.use({
  onResponse({ request, response }) {
    // A 401 from sign-in itself means "wrong password", not "session lost".
    if (response.status === 401 && !new URL(request.url).pathname.endsWith("/api/session")) {
      queryClient.setQueryData(sessionQuery.queryKey, (old: Session | undefined) =>
        old ? { ...old, operator: null } : old
      )
      onSessionLost()
    }
    // The server decides what a role may do. Wherever it says no, the operator is told why nothing happened.
    if (response.status === 403) {
      toast.error("Your role does not allow that", {
        id: "forbidden",
        description: "An owner of this installation can give you another role.",
      })
    }
  },
})

/* --------------------------------- Status --------------------------------- */

export const statusQuery = queryOptions({
  queryKey: ["status"],
  queryFn: async ({ signal }): Promise<Status> => {
    const { data, response } = await api.GET("/api/status", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  // The rail shows this at all times, so it must notice a server that went away.
  refetchInterval: 15_000,
  retry: false,
})

export type ServerState =
  | { kind: "checking" }
  | { kind: "unreachable" }
  | { kind: "database-down"; status: Status }
  | { kind: "ready"; status: Status }

/** One answer to "is the server there?", shared by the rail and the pages. */
export function useServerState(): ServerState {
  const { data, isPending, isError } = useQuery(statusQuery)
  if (isPending) return { kind: "checking" }
  if (isError || !data) return { kind: "unreachable" }
  if (data.database !== "ok") return { kind: "database-down", status: data }
  return { kind: "ready", status: data }
}

/* ------------------------------ Installation ------------------------------ */

export const installationQuery = queryOptions({
  queryKey: ["installation"],
  queryFn: async ({ signal }): Promise<Installation> => {
    const { data, response } = await api.GET("/api/installation", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/* ------------------------------- Connection ------------------------------- */

/** The installation's connection to Power BI, or null when nothing is connected. */
export const connectionQuery = queryOptions({
  queryKey: ["connection"],
  queryFn: async ({ signal }): Promise<Connection | null> => {
    const { data, response } = await api.GET("/api/connection", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data.connection ?? null
  },
  retry: false,
})

/** Whether the machine running the server has an Azure CLI sign-in. Asking starts `az`, so it is not repeated needlessly. */
export const azureCliQuery = queryOptions({
  queryKey: ["connection", "azure-cli"],
  queryFn: async ({ signal }) => {
    const { data, response } = await api.GET("/api/connection/azure-cli", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  staleTime: 60_000,
  retry: false,
})

/** Which ways of connecting without a person's sign-in the server was set up for. Asking contacts nobody. */
export const connectionMethodsQuery = queryOptions({
  queryKey: ["connection", "methods"],
  queryFn: async ({ signal }) => {
    const { data, response } = await api.GET("/api/connection/methods", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  staleTime: 60_000,
  retry: false,
})

export const capacitiesQuery = queryOptions({
  queryKey: ["connection", "capacities"],
  // For a real connection this is a live request to Microsoft: do not repeat it on every visit,
  // and never just because the window got focus again. Only the scope step asks for it.
  staleTime: 5 * 60_000,
  refetchOnWindowFocus: false,
  refetchOnReconnect: false,
  queryFn: async ({ signal }): Promise<Capacity[]> => {
    const { data, response } = await api.GET("/api/connection/capacities", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/* --------------------------------- Import --------------------------------- */

/** The most recent import, or null. While one runs this is asked again every moment, so progress shows. */
export const latestImportQuery = queryOptions({
  queryKey: ["import", "latest"],
  queryFn: async ({ signal }): Promise<SyncRun | null> => {
    const { data, response } = await api.GET("/api/sync/latest", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data.run ?? null
  },
  refetchInterval: (query) => (query.state.data?.status === "Running" ? 700 : false),
  retry: false,
})

export const estateQuery = queryOptions({
  queryKey: ["estate", "summary"],
  queryFn: async ({ signal }): Promise<EstateSummary> => {
    const { data, response } = await api.GET("/api/estate", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

export const workspacesQuery = queryOptions({
  queryKey: ["estate", "workspaces"],
  queryFn: async ({ signal }): Promise<WorkspaceCell[]> => {
    const { data, response } = await api.GET("/api/estate/workspaces", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** Past imports, newest first. */
export const importsQuery = queryOptions({
  queryKey: ["import", "runs"],
  queryFn: async ({ signal }): Promise<SyncRun[]> => {
    const { data, response } = await api.GET("/api/sync/runs", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/* ------------------------------- API receipt ------------------------------- */

export const receiptQuery = (outcome?: RequestOutcome) =>
  queryOptions({
    queryKey: ["receipt", outcome ?? "all"],
    queryFn: async ({ signal }): Promise<Receipt> => {
      const { data, response } = await api.GET("/api/requests", { signal, params: { query: { outcome } } })
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    retry: false,
  })

/* -------------------------------- Customers -------------------------------- */

/** The naming rule in force, the one PBI-Ops proposes, and what it does to the imported workspaces. */
export const namingRuleQuery = queryOptions({
  queryKey: ["customers", "rule"],
  queryFn: async ({ signal }): Promise<NamingRuleState> => {
    const { data, response } = await api.GET("/api/customers/rule", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** Every customer with its health and totals. */
export const customersQuery = queryOptions({
  queryKey: ["customers", "list"],
  queryFn: async ({ signal }): Promise<CustomerSummary[]> => {
    const { data, response } = await api.GET("/api/customers", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

export const customerQuery = (id: string) =>
  queryOptions({
    queryKey: ["customers", "detail", id],
    queryFn: async ({ signal }): Promise<CustomerDetail | null> => {
      const { data, response } = await api.GET("/api/customers/{id}", { signal, params: { path: { id } } })
      if (response.status === 404) return null
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    retry: false,
  })

/* --------------------------------- Catalog --------------------------------- */

/** The standard reports and models, worked out from what customers have. */
export const catalogQuery = queryOptions({
  queryKey: ["catalog", "list"],
  queryFn: async ({ signal }): Promise<Catalog> => {
    const { data, response } = await api.GET("/api/catalog", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

export const catalogItemQuery = (name: string, kind: CatalogKind) =>
  queryOptions({
    queryKey: ["catalog", "item", kind, name],
    queryFn: async ({ signal }): Promise<CatalogItemDetail | null> => {
      const { data, response } = await api.GET("/api/catalog/item", { signal, params: { query: { name, kind } } })
      if (response.status === 404) return null
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    retry: false,
  })

/** Rules on an item, or takes the ruling back with null. Everything worked out from the catalog is read again. */
export async function decideCatalogItem(name: string, kind: CatalogKind, isStandard: boolean | null) {
  const { response } = await api.PUT("/api/catalog/decision", { body: { name, kind, isStandard } })
  if (!response.ok) throw new Error(`The server answered ${response.status}.`)
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: ["catalog"] }),
    queryClient.invalidateQueries({ queryKey: ["customers"] }),
    queryClient.invalidateQueries({ queryKey: ["packs"] }),
    // What is standard is what a new customer is given, so what onboarding offers has changed too.
    queryClient.invalidateQueries({ queryKey: ["plans", "options"] }),
  ])
}

/* ---------------------------------- Packs ---------------------------------- */

/** The packs, and what looks like one in what customers already have. */
export const packsQuery = queryOptions({
  queryKey: ["packs", "list"],
  queryFn: async ({ signal }): Promise<Packs> => {
    const { data, response } = await api.GET("/api/packs", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

export const packQuery = (id: string) =>
  queryOptions({
    queryKey: ["packs", "detail", id],
    queryFn: async ({ signal }): Promise<PackDetail | null> => {
      const { data, response } = await api.GET("/api/packs/{id}", { signal, params: { path: { id } } })
      if (response.status === 404) return null
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    retry: false,
  })

/** What a customer should have follows its packs, so everything worked out from that is read again. */
async function packsChanged() {
  await Promise.all(
    [["packs"], ["catalog"], ["customers"], ["findings"], ["plans", "options"]].map((queryKey) => queryClient.invalidateQueries({ queryKey }))
  )
}

export interface PackItemKey {
  name: string
  kind: CatalogKind
}

/** Makes a pack. Nothing in Power BI changes. Returns its ID. */
export async function createPack(body: { name: string; items: PackItemKey[]; customerIds: string[] }) {
  const result = await api.POST("/api/packs", { body }).catch(() => null)
  if (!result) throw new FieldError("The server did not answer. Nothing was saved.")
  if (!result.data) throw refused(result.error, result.response.status)
  await packsChanged()
  return result.data.id
}

/** Renames a pack, changes what is in it, or says who has it. What is left out stays as it is. */
export async function savePack(id: string, body: { name?: string; items?: PackItemKey[]; customerIds?: string[] }) {
  const result = await api
    .PUT("/api/packs/{id}", { params: { path: { id } }, body: { name: body.name ?? null, items: body.items ?? null, customerIds: body.customerIds ?? null } })
    .catch(() => null)
  if (!result) throw new FieldError("The server did not answer. Nothing was saved.")
  if (!result.response.ok) throw refused(result.error, result.response.status)
  await packsChanged()
}

export async function deletePack(id: string) {
  const result = await api.DELETE("/api/packs/{id}", { params: { path: { id } } }).catch(() => null)
  if (!result?.response.ok) throw new FieldError("The server did not answer. The pack was not removed.")
  await packsChanged()
}

/** Gives a customer a pack, or takes it back. Nothing in Power BI changes either way. */
export async function givePack(id: string, customerId: string, given: boolean) {
  const params = { path: { id, customerId } }
  const result = await (given
    ? api.PUT("/api/packs/{id}/customers/{customerId}", { params })
    : api.DELETE("/api/packs/{id}/customers/{customerId}", { params })
  ).catch(() => null)
  if (!result?.response.ok) throw new FieldError("The server did not answer. Nothing was saved.")
  await packsChanged()
}

/* ---------------------------- Fleet-wide views ---------------------------- */

export const fleetConnectionsQuery = queryOptions({
  queryKey: ["fleet", "connections"],
  queryFn: async ({ signal }): Promise<FleetConnections> => {
    const { data, response } = await api.GET("/api/fleet/connections", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

export const fleetRefreshQuery = queryOptions({
  queryKey: ["fleet", "refresh"],
  queryFn: async ({ signal }): Promise<FleetRefresh> => {
    const { data, response } = await api.GET("/api/fleet/refresh", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

export const fleetAccessQuery = queryOptions({
  queryKey: ["fleet", "access"],
  queryFn: async ({ signal }): Promise<FleetAccess> => {
    const { data, response } = await api.GET("/api/fleet/access", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/* --------------------------------- Findings --------------------------------- */

/** Everything that needs attention across the fleet. A customer's health is the roll-up of these. */
export const findingsQuery = queryOptions({
  queryKey: ["findings"],
  queryFn: async ({ signal }): Promise<Findings> => {
    const { data, response } = await api.GET("/api/findings", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** Dismisses a finding or brings it back. Health is worked out from findings, so customers are read again too. */
export async function dismissFinding(key: string, dismissed: boolean) {
  const { response } = await api.PUT("/api/findings/dismissal", { body: { key, dismissed } })
  if (!response.ok) throw new Error(`The server answered ${response.status}.`)
  await Promise.all([
    queryClient.invalidateQueries({ queryKey: ["findings"] }),
    queryClient.invalidateQueries({ queryKey: ["customers"] }),
  ])
}

/* --------------------------------- Changes --------------------------------- */

/** Every plan, newest first, and whether this connection can be changed at all. */
export const plansQuery = queryOptions({
  queryKey: ["plans", "list"],
  queryFn: async ({ signal }): Promise<PlanList> => {
    const { data, response } = await api.GET("/api/plans", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  // A plan that is running moves on by itself; the list follows it.
  refetchInterval: (query) => (query.state.data?.plans.some((x) => x.status === "Running") ? 1500 : false),
  retry: false,
})

/** One plan with every step. While it runs this is asked again every moment, so progress shows. */
export const planQuery = (id: string) =>
  queryOptions({
    queryKey: ["plans", "detail", id],
    queryFn: async ({ signal }): Promise<Plan | null> => {
      const { data, response } = await api.GET("/api/plans/{id}", { signal, params: { path: { id } } })
      if (response.status === 404) return null
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    refetchInterval: (query) => (query.state.data?.plan.status === "Running" ? 700 : false),
    retry: false,
  })

/** What a new customer would be given, worked out from how the fleet is set up. */
export const planOptionsQuery = queryOptions({
  queryKey: ["plans", "options"],
  queryFn: async ({ signal }): Promise<PlanOptions> => {
    const { data, response } = await api.GET("/api/plans/options", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** Writes a plan down. Nothing is changed. Returns the plan, or what was wrong with the request, by field. */
export async function createPlan(body: CreatePlanRequest): Promise<{ plan: Plan } | { errors: Record<string, string[]> }> {
  const { data, error, response } = await api.POST("/api/plans", { body })
  if (data) {
    await queryClient.invalidateQueries({ queryKey: ["plans", "list"] })
    return { plan: data }
  }
  if (response.status === 400 && error && "errors" in error && error.errors) return { errors: error.errors as Record<string, string[]> }
  throw new Error(`The server answered ${response.status}.`)
}

/** What a plan changed is on every screen, so once one stops everything worked out from the fleet is read again. */
export async function fleetChanged() {
  await Promise.all(
    ["plans", "customers", "findings", "catalog", "packs", "fleet", "estate", "import", "usage", "subscriptions"].map((key) => queryClient.invalidateQueries({ queryKey: [key] }))
  )
}

/** A credential for a connection a plan creates. It goes to the server with the request to apply and is kept nowhere. */
export interface PlanCredential {
  connectionName: string
  username: string
  password: string
}

async function act(id: string, verb: "apply" | "continue" | "cancel", confirm?: string | null, credentials: PlanCredential[] = []) {
  const path = verb === "apply" ? "/api/plans/{id}/apply" : verb === "continue" ? "/api/plans/{id}/continue" : "/api/plans/{id}/cancel"
  // The body is not part of the contract: a plan in the demo fleet is started without one. Where a plan
  // asks for what it changes to be typed, that is sent as typed.
  const { error, response } = await api.POST(path, {
    params: { path: { id } },
    ...(confirm || credentials.length > 0 ? { body: { confirm: confirm ?? undefined, credentials } as never } : {}),
  })
  if (!response.ok) {
    const problem = error as { title?: string; detail?: string } | undefined
    throw new Error([problem?.title, problem?.detail].filter(Boolean).join(" ") || `The server answered ${response.status}.`)
  }
  await queryClient.invalidateQueries({ queryKey: ["plans"] })
}

export const applyPlan = (id: string, confirm?: string | null, credentials?: PlanCredential[]) => act(id, "apply", confirm, credentials)
export const continuePlan = (id: string, confirm?: string | null, credentials?: PlanCredential[]) => act(id, "continue", confirm, credentials)
export const cancelPlan = (id: string) => act(id, "cancel")

/** Approves a plan as the second person. Nothing is changed in Power BI. */
export async function approvePlan(id: string) {
  const { error, response } = await api.POST("/api/plans/{id}/approve", { params: { path: { id } } })
  if (!response.ok) {
    const problem = error as { title?: string; detail?: string } | undefined
    throw new Error([problem?.title, problem?.detail].filter(Boolean).join(" ") || `The server answered ${response.status}.`)
  }
  await queryClient.invalidateQueries({ queryKey: ["plans"] })
}

/**
 * Asks whether the identity PBI-Ops signs in as has the rights the plan's remaining steps need.
 * The server reads from Power BI to answer. Nothing is changed, and the plan is left as it is.
 */
export async function checkPlanRights(id: string): Promise<PlanRights> {
  const result = await api.POST("/api/plans/{id}/rights", { params: { path: { id } } }).catch(() => null)
  if (!result) throw new Error("The server did not answer. Check that it is running, then try again.")
  const { data, error, response } = result
  if (data) return data
  const problem = error as { title?: string; detail?: string } | undefined
  throw new Error([problem?.title, problem?.detail].filter(Boolean).join(" ") || `The server answered ${response.status}.`)
}

export async function deletePlan(id: string) {
  const { response } = await api.DELETE("/api/plans/{id}", { params: { path: { id } } })
  if (!response.ok) throw new Error(`The server answered ${response.status}.`)
  await queryClient.invalidateQueries({ queryKey: ["plans", "list"] })
}

/* -------------------------------- Releases -------------------------------- */

/** The uploaded releases of one catalog item, newest first. */
export const releasesQuery = (name: string, kind: CatalogKind) =>
  queryOptions({
    queryKey: ["releases", kind, name],
    queryFn: async ({ signal }): Promise<ReleaseList> => {
      const { data, response } = await api.GET("/api/releases", { signal, params: { query: { name, kind } } })
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    retry: false,
  })

/**
 * One release looked at before it goes out: what its file holds, what changed since another release, and what
 * was checked against the fleet. Compared with the release uploaded just before unless another is named.
 */
export const releaseQuery = (id: string, since?: string, environment?: string) =>
  queryOptions({
    queryKey: ["releases", "detail", id, since ?? null, environment ?? null],
    queryFn: async ({ signal }): Promise<ReleaseDetail | null> => {
      const { data, response } = await api.GET("/api/releases/{id}", {
        signal,
        params: { path: { id }, query: { ...(since ? { since } : {}), ...(environment ? { environment } : {}) } },
      })
      if (response.status === 404) return null
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    retry: false,
  })

/** Every release there is, for finding one by its ID. */
export const allReleasesQuery = queryOptions({
  queryKey: ["releases", "all"],
  queryFn: async ({ signal }): Promise<ReleaseList> => {
    const { data, response } = await api.GET("/api/releases", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** Uploads a report file as a release. Nothing is published by uploading. Returns the release, or why the file was refused. */
export async function uploadRelease(file: File, name: string, version: string): Promise<{ release: Release } | { problem: string }> {
  const { data, error, response } = await api.POST("/api/releases", {
    params: { query: { name, version: version.trim() || undefined, fileName: file.name } },
    // The body is the file itself, sent as it is.
    body: file as unknown as string,
    bodySerializer: (body) => body as unknown as Blob,
    headers: { "Content-Type": "application/octet-stream" },
  })
  if (data) {
    // A release of a report nobody has yet puts that report in the catalog, so the catalog is read again too.
    await Promise.all(
      [["releases"], ["plans", "options"], ["catalog"]].map((queryKey) => queryClient.invalidateQueries({ queryKey }))
    )
    return { release: data }
  }
  const problem = error as { title?: string; detail?: string; errors?: Record<string, string[]> } | undefined
  const first = problem?.errors ? Object.values(problem.errors)[0]?.[0] : undefined
  if (first) return { problem: first }
  if (problem?.title) return { problem: [problem.title, problem.detail].filter(Boolean).join(" ") }
  throw new Error(`The server answered ${response.status}.`)
}

export async function deleteRelease(id: string) {
  const { error, response } = await api.DELETE("/api/releases/{id}", { params: { path: { id } } })
  if (!response.ok) {
    const problem = error as { title?: string; detail?: string } | undefined
    throw new Error([problem?.title, problem?.detail].filter(Boolean).join(" ") || `The server answered ${response.status}.`)
  }
  // With its last release gone, a report nobody has leaves the catalog.
  await Promise.all([["releases"], ["catalog"]].map((queryKey) => queryClient.invalidateQueries({ queryKey })))
}

/* --------------------------------- Binding --------------------------------- */

/** Which kind of connection semantic models and paginated reports read through. */
export const bindingQuery = queryOptions({
  queryKey: ["fleet", "binding"],
  queryFn: async ({ signal }): Promise<Binding> => {
    const { data, response } = await api.GET("/api/fleet/binding", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** Rules which connection each kind of item reads through; null hands the choice back to PBI-Ops. */
export async function setBinding(modelPattern: string | null, paginatedPattern: string | null) {
  const { data, response } = await api.PUT("/api/fleet/binding", { body: { modelPattern, paginatedPattern } })
  if (!data) throw new Error(`The server answered ${response.status}.`)
  queryClient.setQueryData(bindingQuery.queryKey, data)
  await queryClient.invalidateQueries({ queryKey: ["plans", "options"] })
}

/* ------------------------------- Environments ------------------------------- */

/** The environments customers live in, in the order a release moves through them. */
export const environmentsQuery = queryOptions({
  queryKey: ["fleet", "environments"],
  queryFn: async ({ signal }): Promise<Environments> => {
    const { data, response } = await api.GET("/api/fleet/environments", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** States the order of the environments, first to last. Where a release goes next follows it. */
export async function setEnvironmentOrder(order: string[]) {
  const result = await api.PUT("/api/fleet/environments", { body: { order } }).catch(() => null)
  if (!result) throw new FieldError("The server did not answer. The order was not saved.")
  if (!result.data) {
    const why = refused(result.error, result.response.status)
    throw new Error(Object.values(why.fields)[0]?.[0] ?? why.message)
  }
  queryClient.setQueryData(environmentsQuery.queryKey, result.data)
  await queryClient.invalidateQueries({ queryKey: ["releases"] })
}

/* --------------------------- Connection templates --------------------------- */

/** How connections are made for a customer: what was written down, what the fleet shows, and the gateways in scope. */
export const connectionTemplatesQuery = queryOptions({
  queryKey: ["fleet", "connection-templates"],
  queryFn: async ({ signal }): Promise<ConnectionTemplates> => {
    const { data, response } = await api.GET("/api/fleet/connection-templates", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** What a refused save says: a sentence, and which field it is about when the server said so. */
export class FieldError extends Error {
  constructor(
    message: string,
    readonly fields: Record<string, string[]> = {}
  ) {
    super(message)
  }
}

function refused(error: unknown, status: number): FieldError {
  const problem = (error ?? {}) as { title?: string; detail?: string; errors?: Record<string, string[]> }
  if (problem.errors) return new FieldError("", problem.errors)
  return new FieldError([problem.title, problem.detail].filter(Boolean).join(" ") || `The server answered ${status}. Try again.`)
}

/** Plans, the onboarding form and the binding choice all follow how connections are made. */
async function templatesChanged(data: ConnectionTemplates) {
  queryClient.setQueryData(connectionTemplatesQuery.queryKey, data)
  await Promise.all([["fleet", "binding"], ["plans", "options"]].map((queryKey) => queryClient.invalidateQueries({ queryKey })))
}

export async function saveTemplate(body: {
  namePattern: string
  type: string
  gatewayId: string | null
  pathTemplate: string
  privacyLevel: string
}) {
  const result = await api.PUT("/api/fleet/connection-templates", { body }).catch(() => null)
  if (!result) throw new FieldError("The server did not answer. Nothing was saved.")
  if (!result.data) throw refused(result.error, result.response.status)
  await templatesChanged(result.data)
}

export async function removeTemplate(namePattern: string) {
  const result = await api.DELETE("/api/fleet/connection-templates", { params: { query: { namePattern } } }).catch(() => null)
  if (!result?.data) throw new FieldError("The server did not answer. Nothing was removed.")
  await templatesChanged(result.data)
}

/** The gateways the connection can see, read live from Power BI: asked for only when someone opens the choice. */
export const gatewayChoicesQuery = queryOptions({
  queryKey: ["connection", "gateways"],
  queryFn: async ({ signal }): Promise<GatewayChoice[]> => {
    const { data, response } = await api.GET("/api/connection/gateways", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  staleTime: 5 * 60_000,
  retry: false,
})

export async function setGateways(gatewayIds: string[]) {
  const result = await api.PUT("/api/connection/gateways", { body: { gatewayIds } }).catch(() => null)
  if (!result) throw new FieldError("The server did not answer. Nothing was saved.")
  if (!result.data) {
    if (result.response.status === 403) throw new FieldError("Only an owner can put a gateway in scope.")
    const failure = refused(result.error, result.response.status)
    throw failure.fields.gatewayIds ? new FieldError(failure.fields.gatewayIds[0] ?? "") : failure
  }
  queryClient.setQueryData(gatewayChoicesQuery.queryKey, result.data)
  await queryClient.invalidateQueries({ queryKey: connectionTemplatesQuery.queryKey })
}

/* ------------------------------ Team and audit ------------------------------ */

/** Everyone who may sign in. Owners only: for anyone else the server answers 403 and this is null. */
export const teamQuery = queryOptions({
  queryKey: ["team"],
  queryFn: async ({ signal }): Promise<Team | null> => {
    const { data, response } = await api.GET("/api/operators", { signal })
    if (response.status === 403) return null
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** Who asked PBI-Ops to do what, newest first. */
export const auditQuery = (actor?: string, failed?: boolean) =>
  queryOptions({
    queryKey: ["audit", actor ?? "everyone", failed === true],
    queryFn: async ({ signal }): Promise<Audit> => {
      const { data, response } = await api.GET("/api/audit", { signal, params: { query: { actor, failed: failed || undefined } } })
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    retry: false,
  })

/** What the server said was wrong, by field, or one sentence for the whole request. */
export type Refusal = { fields: Record<string, string[]>; message: string | null }

export function refusal(error: unknown, status: number): Refusal {
  const problem = (error ?? {}) as { title?: string; detail?: string; errors?: Record<string, string[]> }
  if (problem.errors) return { fields: problem.errors, message: null }
  return { fields: {}, message: [problem.title, problem.detail].filter(Boolean).join(" ") || `The server answered ${status}.` }
}

/* -------------------------------- API keys -------------------------------- */

/** The keys other systems call PBI-Ops with. Owners only: for anyone else this is null. */
export const apiKeysQuery = queryOptions({
  queryKey: ["keys"],
  queryFn: async ({ signal }): Promise<ApiKey[] | null> => {
    const { data, response } = await api.GET("/api/keys", { signal })
    if (response.status === 403) return null
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/* ------------------------- Webhooks and expectations ------------------------- */

/** The addresses PBI-Ops tells about events. Owners only: for anyone else this is null. */
export const webhooksQuery = queryOptions({
  queryKey: ["webhooks", "list"],
  queryFn: async ({ signal }): Promise<WebhookList | null> => {
    const { data, response } = await api.GET("/api/webhooks", { signal })
    if (response.status === 403) return null
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  // A delivery on its way finishes by itself; the list follows it.
  refetchInterval: (query) => (query.state.data?.webhooks.some((x) => x.waiting > 0) ? 2000 : false),
  retry: false,
})

export const webhookDeliveriesQuery = (id: string) =>
  queryOptions({
    queryKey: ["webhooks", "deliveries", id],
    queryFn: async ({ signal }): Promise<WebhookDelivery[]> => {
      const { data, response } = await api.GET("/api/webhooks/{id}/deliveries", { signal, params: { path: { id } } })
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    refetchInterval: (query) => (query.state.data?.some((x) => x.state === "waiting") ? 2000 : false),
    retry: false,
  })

/** The customers that are expected to exist, each with whether Power BI has it. */
export const expectedCustomersQuery = queryOptions({
  queryKey: ["expected-customers"],
  queryFn: async ({ signal }): Promise<ExpectedCustomers> => {
    const { data, response } = await api.GET("/api/expected-customers", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/* --------------------------------- Alerts --------------------------------- */

/** Where PBI-Ops says that something went wrong, and how the messages are going. */
export const alertsQuery = queryOptions({
  queryKey: ["alerts", "list"],
  queryFn: async ({ signal }): Promise<AlertList> => {
    const { data, response } = await api.GET("/api/alerts", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  // A message on its way finishes by itself; the list follows it.
  refetchInterval: (query) => (query.state.data?.alerts.some((x) => x.waiting > 0) ? 2000 : false),
  retry: false,
})

export const alertDeliveriesQuery = (id: string) =>
  queryOptions({
    queryKey: ["alerts", "deliveries", id],
    queryFn: async ({ signal }): Promise<AlertDelivery[]> => {
      const { data, response } = await api.GET("/api/alerts/{id}/deliveries", { signal, params: { path: { id } } })
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    refetchInterval: (query) => (query.state.data?.some((x) => x.state === "waiting") ? 2000 : false),
    retry: false,
  })

/* ------------------------------ Subscriptions ------------------------------ */

/** The Power BI subscriptions on the fleet's reports, as the imports read them. */
export const subscriptionsQuery = queryOptions({
  queryKey: ["subscriptions", "fleet"],
  queryFn: async ({ signal }): Promise<FleetSubscriptions> => {
    const { data, response } = await api.GET("/api/subscriptions", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
})

/* ---------------------------------- Usage --------------------------------- */

export const usageQuery = queryOptions({
  queryKey: ["usage", "fleet"],
  queryFn: async ({ signal }): Promise<FleetUsage> => {
    const { data, response } = await api.GET("/api/usage", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

export const customerUsageQuery = (id: string) =>
  queryOptions({
    queryKey: ["usage", "customer", id],
    queryFn: async ({ signal }): Promise<CustomerUsage | null> => {
      const { data, response } = await api.GET("/api/customers/{id}/usage", { signal, params: { path: { id } } })
      if (response.status === 404) return null
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    retry: false,
  })

/** How old, in hours, a customer's data may be. Owners only. */
export async function saveFreshnessPromise(hours: number) {
  const result = await api.PUT("/api/fleet/freshness", { body: { hours } }).catch(() => null)
  if (!result) throw new Error("The server could not be reached. Check that it is running, then try again.")
  const { data, error, response } = result
  if (data) {
    await queryClient.invalidateQueries({ queryKey: fleetRefreshQuery.queryKey })
    await Promise.all(["customers", "findings"].map((key) => queryClient.invalidateQueries({ queryKey: [key] })))
    return data
  }
  if (response.status === 403) throw new Error("Only an owner can change the promise.")
  const problem = (error ?? {}) as { errors?: Record<string, string[]>; title?: string }
  throw new Error(problem.errors?.hours?.[0] ?? problem.title ?? `The server answered ${response.status}. Try again.`)
}

/* -------------------------------- Promotion ------------------------------- */

export const promotionQuery = (reportId: string, name?: string) =>
  queryOptions({
    queryKey: ["catalog", "promotion", reportId, name ?? ""],
    queryFn: async ({ signal }): Promise<Promotion | null> => {
      const { data, response } = await api.GET("/api/catalog/promote/{reportId}", {
        signal,
        params: { path: { reportId }, query: { name: name?.trim() || undefined } },
      })
      if (response.status === 404) return null
      if (!data) throw new Error(`The server answered ${response.status}.`)
      return data
    },
    retry: false,
  })

/**
 * Makes a customer's report a release of a standard item. Without a file, a paginated report's definition is fetched
 * from Power BI by the server; a Power BI report's file is always uploaded.
 */
export async function promoteReport(
  reportId: string,
  input: { name: string; version: string; file: File | null }
): Promise<{ release: Release } | { problem: string }> {
  const { data, error, response } = await api.POST("/api/catalog/promote/{reportId}", {
    params: {
      path: { reportId },
      query: { name: input.name.trim() || undefined, version: input.version.trim() || undefined, fileName: input.file?.name },
    },
    body: (input.file ?? new Blob([])) as unknown as string,
    bodySerializer: (body) => body as unknown as Blob,
    headers: { "Content-Type": "application/octet-stream" },
  })
  if (data) {
    await Promise.all(
      [["releases"], ["plans", "options"], ["catalog"], ["customers"], ["findings"]].map((queryKey) => queryClient.invalidateQueries({ queryKey }))
    )
    return { release: data }
  }
  const problem = error as { title?: string; detail?: string; errors?: Record<string, string[]> } | undefined
  const first = problem?.errors ? Object.values(problem.errors)[0]?.[0] : undefined
  if (first) return { problem: first }
  if (problem?.title) return { problem: [problem.title, problem.detail].filter(Boolean).join(" ") }
  throw new Error(`The server answered ${response.status}.`)
}

/** Gives a semantic model its own freshness promise, leaves it out (counted false), or holds it to the fleet's (hours null). */
export async function saveModelPromise(name: string, hours: number | null, counted: boolean) {
  const result = await api.PUT("/api/fleet/freshness/models", { body: { name, hours, counted } }).catch(() => null)
  if (!result) throw new Error("The server could not be reached. Check that it is running, then try again.")
  const { data, error, response } = result
  if (data) {
    await queryClient.invalidateQueries({ queryKey: fleetRefreshQuery.queryKey })
    await Promise.all(["customers", "findings"].map((key) => queryClient.invalidateQueries({ queryKey: [key] })))
    return data
  }
  if (response.status === 403) throw new Error("Only an owner can change a promise.")
  const problem = (error ?? {}) as { errors?: Record<string, string[]>; title?: string }
  throw new Error(Object.values(problem.errors ?? {})[0]?.[0] ?? problem.title ?? `The server answered ${response.status}. Try again.`)
}

/* --------------------------------- Tenants -------------------------------- */

export const tenantsQuery = queryOptions({
  queryKey: ["tenants"],
  queryFn: async ({ signal }): Promise<Tenant[]> => {
    const { data, response } = await api.GET("/api/tenants", { signal })
    if (!data) throw new Error(`The server answered ${response.status}.`)
    return data
  },
  retry: false,
})

/** Works in another tenant. Everything on screen belongs to the one before, so the app starts again at the fleet. */
export async function selectTenant(id: string) {
  const { response } = await api.POST("/api/tenants/{id}/select", { params: { path: { id } } })
  if (!response.ok) throw new Error(`The server answered ${response.status}.`)
  window.location.assign("/")
}

export async function renameTenant(id: string, name: string) {
  const { data, error, response } = await api.PUT("/api/tenants/{id}", { params: { path: { id } }, body: { name } })
  if (data) {
    await queryClient.invalidateQueries({ queryKey: tenantsQuery.queryKey })
    await queryClient.invalidateQueries({ queryKey: connectionQuery.queryKey })
    return data
  }
  if (response.status === 403) throw new Error("Only an owner can rename a tenant.")
  const problem = (error ?? {}) as { errors?: Record<string, string[]>; title?: string }
  throw new Error(Object.values(problem.errors ?? {})[0]?.[0] ?? problem.title ?? `The server answered ${response.status}.`)
}

