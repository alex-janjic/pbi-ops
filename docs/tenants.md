# More than one tenant

One installation can look after several Power BI tenants: a consultancy with a tenant per client, or a group with a tenant per company. Each tenant is one connection to Power BI, with everything imported through it and everything decided about it.

## What a tenant has of its own

| Of its own | Shared by every tenant |
|---|---|
| Its connection: how PBI-Ops signs in, what it may do, its capacities in scope | The team: who may sign in, and their roles |
| Its estate: workspaces, reports, models, gateways, connections, access, refresh state, usage, subscriptions | Single sign-on |
| Its customers, naming rule, catalog, packs, releases, plans and environments | The audit log |
| Its findings and dismissals, freshness promises, expected customers | Whether plans need a second person |
| Its webhooks, alerts and API keys | The server's own settings |
| Its API receipt, and its hourly budgets for Microsoft, which limits each Microsoft tenant on its own | |

Every screen shows one tenant at a time: the one named at the top of the navigation. Choosing another there shows everything for that one.

## Adding a tenant

An owner chooses **Add a tenant** in the tenant switcher. That opens the Connect step for a further tenant: sign in to it, choose its scope, import it, and confirm its customers, as for the first one. The tenants there are stay as they are.

A further tenant is named after how it signs in, with a number, until an owner renames it on the System screen.

The same estate is never connected twice. The demo fleet can be one tenant, and a Microsoft tenant can be connected once: a workspace belongs to one tenant only. To read more of a tenant, put more of its capacities in its scope instead.

## API keys and webhooks

An API key belongs to the tenant it was created in, and works only in that tenant: the host API answers for that tenant's customers and nothing else, whatever the request says. A product that serves several tenants uses one key per tenant. Webhooks and alerts are made per tenant too, and tell about that tenant only.

## How it is kept apart

Every query of tenant data is filtered to the tenant being worked in by the database layer itself, so no screen or API can reach another tenant's data by leaving a filter out. Something new is saved as belonging to the tenant it was made in. Background work, such as an import or a plan, works in the tenant it belongs to.

## Disconnecting

Disconnecting on the System screen forgets the tenant being worked in and everything imported or decided for it. Nothing in Power BI is touched, and the other tenants stay.

## Metrics

`/metrics` counts every tenant together, and `pbiops_tenants` says how many there are. See [Operations](operations.md#metrics).
