# Security model

PBI-Ops is given an identity in your Power BI tenant. This page says what it does with it, what it cannot do, and how you can check.

Two things are kept apart on purpose, in the code and on this page: **reading**, which is how PBI-Ops knows your estate, and **changing**, which only ever happens when a person applies a plan.

## Reading

Everything PBI-Ops reads leaves through one guard. The guard holds a list of exact routes and refuses anything else before it is sent:

| Route | Why |
|---|---|
| `GET capacities` | The capacities you can choose from. |
| `GET admin/groups` | Workspaces with their reports and semantic models, and their access for as long as Microsoft still lists it there. |
| `GET admin/capacities/{id}/refreshables` | Refresh state and schedules. |
| `POST admin/workspaces/getInfo`, `GET admin/workspaces/scanStatus/{id}`, `GET admin/workspaces/scanResult/{id}` | Microsoft's metadata scanner, for which connection each semantic model uses and who has access to each workspace. |
| `GET /v1/gateways`, `GET /v1/connections` (Fabric) | Gateways and connections. Never a credential. |
| `GET groups/{id}/reports/{id}/Export` | A paginated report's definition, when an operator makes a customer's report standard. Only from a workspace in scope, never with a model or its data; anything that is not a report definition is thrown away, never kept. See [Changes](changes.md#making-a-customers-report-standard). |
| `GET admin/activityevents` | How often reports are opened, for [Usage](usage.md). One UTC day per request, and only the activity of opening a report. An owner can switch it off. |
| `GET admin/users/{id}/subscriptions` | The email subscriptions one person owns, for [Subscriptions](subscriptions.md). The person is named by their ID, never by an email address. |

The scanner request is the one request here that is not a GET. It asks Microsoft to prepare metadata; it changes nothing. The guard checks it too: every workspace in it must be in scope, and the extraction of schemas and expressions is off.

The scanner is asked for users (`getArtifactUsers`), because that is where Microsoft keeps who has access to a workspace: it has announced that the workspace list will stop saying it. The answer also names who may open single reports and models. PBI-Ops reads the workspace's own list and nothing of the rest. Where Microsoft says nothing about a workspace's access, what was stored is kept and the import says so; silence is never taken for a workspace everyone has left. The import's access step also says which of the two it read from, the scan or the workspace list.

The activity log covers the whole tenant and names who did what. The guard lets through only one day at a time, filtered to reports being opened; any other filter, or none, is refused. Of what comes back, only events of workspaces in scope are counted, and only counts are kept: how often each report was opened each day, and by how many people. Who opened it is never stored.

Power BI lists subscriptions only per person, and a person is not a capacity or a workspace, so that route cannot be held to the scope the way the others are. PBI-Ops asks only for people listed with access to a workspace in scope, and for owners of subscriptions it already found there. Of their subscriptions, only those on reports in scope are kept; who receives one is not read.

Things that would be reads and are still refused: downloading a Power BI report's file or a semantic model, exporting dataflows, and every other kind of activity. PBI-Ops does not need them, so they are not on the list.

The guard also refuses anything that is not HTTPS, any other host, redirects to somewhere not on the list, and query parameters a route does not expect. Nothing that reads can change anything: the code that reads has no route that would.

## Only what you put in scope

You choose the capacities PBI-Ops works in. The filter is added by the client itself, so no screen or caller can leave it out. Some of Microsoft's lists cover the whole tenant (gateways, connections); those are filtered in memory, and only rows tied to a workspace in scope are stored. A gateway is in scope when a semantic model in scope reads through it, or when an owner puts it in scope by hand; of what is on a gateway chosen by hand, only the connections named after a workspace in scope are stored. The same scope bounds every change: see below.

## The API receipt

Every request to Microsoft is written down: when, which route, the answer's status and how long it took. No address with IDs, no body and no token. The API receipt screen shows the list, so you can see exactly what was sent, reads and changes alike. A request a guard refused is on the list too, marked as refused.

## Changing

PBI-Ops changes Power BI in one way only: a person writes a **plan**, reads its steps, and applies it. Nothing is changed in the background, on a schedule or as a side effect of reading. Onboarding a customer, rolling out a release, repairing and offboarding are all plans.

**The owner decides whether, and how far.** Every connection has a mode, chosen during setup and changed on the System screen by an owner:

- **Read and change.** Plans can be applied to what is in the capacities in scope.
- **Change only what PBI-Ops creates.** Plans can create workspaces and work in those. Every workspace that was there before is refused, by ID, and so is every gateway. A workspace that already exists under the name a plan wants to create is left alone.
- **Read only.** Plans can be written and read, not applied.

Whoever runs the server can hold every connection back with `Writes__Mode` (`ManagedOnly` or `Off`), whatever was chosen on screen. The narrower of the two counts. An installation connected before PBI-Ops could apply changes stays read-only until its owner chooses otherwise.

**A change cannot leave its scope.** The code that changes Power BI is one assembly, `PbiOps.Writes`, reached from one class in the server. Every request it sends passes a guard of its own, with its own list of exact routes, and is checked against the scope it was handed for that plan: the capacities in scope, the workspaces imported from them (or, in the narrow mode, only the ones PBI-Ops created), and the gateways those workspaces use. A request that names any other workspace, gateway or capacity is refused before it is sent. So are routes a plan has no business with: there is none that deletes a gateway or a capacity, changes a tenant setting, or reads data out of a model.

**Applying is deliberate.** In a real tenant the word to go is not enough: whoever applies a plan types what it changes, the workspace's name or how many workspaces. Steps that remove something are marked and counted before the plan starts. Plans run one at a time, every step is safe to repeat, and a plan that stops can be continued or left where it is.

**It acts with the identity's own rights.** PBI-Ops has no rights of its own: a step the identity may not carry out fails with Power BI's answer. Give a service principal only the rights the plans you use need; see [Connecting Power BI](connecting.md#service-principal). Before applying, a plan's [rights can be checked](changes.md#checking-rights-first); that check only reads, and what it asks is on the API receipt.

Embed tokens and exports change nothing in Power BI, but they are not reads: each makes Power BI do something. They go with changes: off on a read-only connection, limited to PBI-Ops's own workspaces in the narrow mode. The code that hands out tokens has a route list of its own, four routes long, and cannot change anything.

Tests fail if any of this stops being true. The details are in `src/PbiOps.Writes/WRITES.md`.

## What PBI-Ops stores

In its own PostgreSQL database:

- the imported estate: names and IDs of workspaces, reports, semantic models, gateways and connections, who has access to which workspace, and refresh state;
- how often each report was opened each day, and by how many people, never who;
- the Power BI subscriptions on reports in scope: what each sends, how often, until when, and who set it up, never who receives it;
- what you decide: the naming rule, catalog rulings, dismissed findings, plans, releases you upload;
- operators, with passwords hashed; API keys, hashed; webhook signing secrets, Teams addresses of alerts and a typed-in client secret, encrypted with a key that is kept in the same database and never leaves the installation;
- the audit log and the API receipt.

It never stores a data source credential. A plan that creates a connection asks for the credential when it is applied, uses it once, and does not keep it.

It does not read report contents or data. It reads metadata only.

## Tenants

An installation can hold [more than one tenant](tenants.md). Every query of tenant data is filtered to the tenant being worked in by the database layer, not by each screen, so a query that forgets to say which tenant still sees only one. An API key works only in its own tenant. Each tenant's requests to Microsoft are counted against its own hourly budgets.

## Who can do what

See [Signing in](signing-in.md). In short: every API route needs a signed-in operator or an API key; a viewer can change nothing; managing the team, keys and webhooks is for owners; every change is in the audit log.

## An AI assistant

Someone's own AI assistant can be connected through the [MCP server](mcp.md), signed in with an API key and held to that key's tenant and permission. It reaches PBI-Ops only, never Power BI. It can read, and with a key that may manage it can write a plan, which changes nothing. Applying a plan asks the person at the assistant's client to confirm, with the same typed text as the Changes screen in a real estate; the assistant has no way to send that confirmation itself. A read-only connection, the scope, and a second person where one is required all hold as they do everywhere else. A connection's password is never asked for through an AI client. `Mcp__Enabled=false` leaves the MCP server out.

## Reporting a problem

If you find a way to make PBI-Ops send something to Microsoft that is not on its route lists, change something without a plan being applied, or reach outside the scope, that is a security bug. Please report it privately through GitHub's **Report a vulnerability** button, as [SECURITY.md](../SECURITY.md) describes, before writing about it in public.
