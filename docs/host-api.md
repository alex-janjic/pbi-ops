# Host API

The host API is what another system calls: the product that shows the reports to your customers, a pipeline, or the [command line](cli.md). It lives under `/api/v1` and is signed in with an API key.

The full contract, with every field, is the server's OpenAPI document at `/openapi/v1.json`.

An AI assistant uses the same keys through the [MCP server](mcp.md), which sits under the same address at `/api/v1/mcp`.

## Keys

An owner creates keys on the Integrations screen. A key is shown once, when it is created; PBI-Ops stores only a hash of it. A key can be revoked at any time and stops working at once.

| A key that may | Can |
|---|---|
| Read | Read customers, reports, parameters and findings, and ask for embed tokens and exports. |
| Manage | Also start an import, replace the list of expected customers, say which packs a customer has, upload a release, and write and start a rollout. |

Send the key with every request:

```
Authorization: Bearer pbiops_...
```

A key cannot be used on the admin API the UI uses, and a signed-in person's session cannot be used on the host API.

Where an installation looks after [more than one tenant](tenants.md), a key belongs to the tenant it was created in and answers for that tenant only. Nothing in a request can point it at another.

## Customers

A customer is named in an address by its **key**, which is its name in lower case, or by its ID.

| Request | Answer |
|---|---|
| `GET /api/v1/status` | Whether Power BI is connected, whether embed tokens and exports are locked, when the last import finished. |
| `GET /api/v1/customers` | Every customer with its health, its workspaces, the packs it has, and how fresh its data is: `freshness` and `dataAsOf`, see [Freshness](freshness.md). |
| `GET /api/v1/customers/{customer}` | One customer with its reports and their IDs, and the packs it has. |
| `GET /api/v1/customers/{customer}/reports?name=` | Its reports, optionally only those of one name. |
| `GET /api/v1/findings?customer=` | The open findings, optionally for one customer. |

This is how a product finds the report to show: ask for the customer, pick the report by name, and keep nothing. PBI-Ops has the current IDs after every import, so there are no IDs to copy into your own database and keep in step.

## Showing a report

```
POST /api/v1/customers/{customer}/reports/{reportId}/embed-token
{ "username": "someone@customer.example", "roles": ["Sales"], "lifetimeMinutes": 60 }
```

All three fields are optional; send `{}` when there is no row-level security to apply. The answer holds the token, when it expires, and the address to embed from.

The report must belong to the customer named in the address. A key cannot reach one customer's report by naming another customer.

Power BI issues an embed token for a paginated report only to a service principal. When PBI-Ops is connected with a person's sign-in, the request for such a token answers `502` and says so; exports and tokens for Power BI reports are not affected.

## Exporting a report

```
POST /api/v1/customers/{customer}/reports/{reportId}/exports
{ "format": "PDF", "parameters": [{ "name": "From", "value": "2026-01-01" }] }
```

Send `{}` for a PDF without parameters. A paginated report can also be exported as XLSX, DOCX, CSV, XML, MHTML or IMAGE; a Power BI report as PPTX or PNG. Repeat a parameter's name to give it several values.

The answer is `202` with the export's ID. Then:

| Request | Answer |
|---|---|
| `GET .../exports/{exportId}` | How far it has got: `Running`, `Succeeded` or `Failed`. |
| `GET .../exports/{exportId}/file` | The file, once it has succeeded. |

`GET /api/v1/customers/{customer}/reports/{reportId}/parameters` lists a paginated report's parameters with their types, defaults and fixed choices. They are read from the newest release of the report uploaded in the catalog; Power BI is not asked.

## Locked

Embed tokens and exports make Power BI do something, so they go with changes. On a connection set to read-only those routes answer `423 Locked` with the reason. On one limited to workspaces PBI-Ops created they work for reports in those workspaces and answer `423` for every other. `GET /api/v1/status` says in `actionsLocked` whether they are off altogether. Everything that reads works. See [What PBI-Ops may do](connecting.md#what-pbi-ops-may-do).

## Imports

| Request | Answer |
|---|---|
| `GET /api/v1/imports/latest` | The most recent import and how far it has got. |
| `POST /api/v1/imports` with `{}` | Starts an import. Needs a key that may manage. `409` when one is running. |

## Expected customers

If your product knows who its customers are, it can tell PBI-Ops. The findings then say which expected customer Power BI does not have, and which customer in Power BI nobody expects.

| Request | Answer |
|---|---|
| `GET /api/v1/expected-customers` | The list, each with whether Power BI has it. |
| `PUT /api/v1/expected-customers` | Replaces the list. Needs a key that may manage. |

```json
{ "customers": [{ "name": "Contoso", "externalId": "crm-42" }] }
```

Nothing in Power BI is changed by this. An empty list turns the comparison off.

A customer on the list can also carry its packs; see below.

## Packs

A [pack](changes.md#packs) is a set of reports only some customers get. If your product knows which customer bought which pack, it can tell PBI-Ops, so nobody ticks boxes by hand. Packs themselves are made on the Catalog screen; through the host API they are read and given.

| Request | Answer |
|---|---|
| `GET /api/v1/packs` | Every pack with what is in it and how many customers have it. |
| `GET /api/v1/customers/{customer}/packs` | The packs a customer has, by name. |
| `PUT /api/v1/customers/{customer}/packs` | Says which packs the customer has. Needs a key that may manage. |

```json
{ "packs": ["Premium", "Benchmarking"] }
```

The list is the whole truth for that customer: a pack that is not on it is taken away, and an empty list takes every pack away. Packs are named as on the Catalog screen, in any spelling of capitals. A name that is no pack answers `400`, names it, and changes nothing.

**A customer that is not in Power BI yet** can be given packs too, because what a customer bought is usually known before it is set up. Name it in the address by its name, as it will appear in workspace names, for example `PUT /api/v1/customers/Contoso/packs`. The answer says `"exists": false`. What you said is kept under that name: when the customer is onboarded, the plan publishes the packs' reports without being asked, and the customer has the packs from its first import on. An ID in the address must be an existing customer's.

The list of expected customers can carry the same, for every customer in one request:

```json
{
  "customers": [
    { "name": "Contoso", "externalId": "crm-42", "packs": ["Premium"] },
    { "name": "Fabrikam", "packs": [] },
    { "name": "Northwind" }
  ]
}
```

A customer listed with `packs` has its packs set to exactly those. One listed without `packs` keeps what it has, and so does one that is no longer on the list: the list says who should exist, not who lost a pack. A name that is no pack refuses the whole request.

Nothing in Power BI is changed by giving or taking a pack. A customer given a pack that lacks one of its reports gets a finding, and a repair publishes the report.

## Publishing from a pipeline

A build pipeline can deliver a report without anyone opening PBI-Ops: upload the file as a release, write a rollout of it, and start it. The [command line](cli.md#publishing-from-a-pipeline) and a [GitHub Action](cli.md#with-github-actions) do these steps for you.

| Request | Answer |
|---|---|
| `POST /api/v1/releases?fileName=&name=&version=` | Uploads a `.rdl` or `.pbix` as a new release. Needs a key that may manage. |
| `GET /api/v1/releases?name=` | The releases, newest first, optionally of one item. |
| `GET /api/v1/releases/{id}?environment=` | What the file holds, what changed since the release before, and what was checked before a rollout. |
| `POST /api/v1/rollouts` | Writes a rollout of a release, and with `"apply": true` starts it. Needs a key that may manage. |
| `GET /api/v1/plans/{id}` | A plan and how far it has got. |
| `POST /api/v1/plans/{id}/apply` | Starts a plan that has been written. Needs a key that may manage. |

**Uploading.** The body is the file itself, sent as `application/octet-stream`. `fileName` says what the file is called; its extension says whether it is a paginated report or a Power BI report. `name` is the catalog item, and defaults to the file name without its extension. `version` is what you call this version, for example the build number; without one, the next free whole number is taken. A version that exists already answers `409`. Uploading publishes nothing.

```bash
curl --fail-with-body -X POST "$PBIOPS_URL/api/v1/releases?fileName=Statement.rdl&version=$BUILD_NUMBER" \
  -H "Authorization: Bearer $PBIOPS_API_KEY" -H "Content-Type: application/octet-stream" \
  --data-binary @Statement.rdl
```

**Rolling out.**

```json
{ "releaseId": "0193a4c2-...", "environment": "UAT", "target": "CustomersWithIt", "pauseAfterFirstWave": true, "apply": true }
```

Only `releaseId` is needed. `environment` is required when customers live in more than one. `target` is `CustomersWithIt` (the default: an update for the customers that have the report), `EveryCustomer`, or `CustomersThatShouldHaveIt`. `customer` limits it to one customer, named as elsewhere. `firstWave` and `waveSize` set the waves. The checks made before a rollout are in the plan's `notes`; they inform and never block.

The answer is `201` with the plan. With `apply`, `applied` says whether it was started. When it could not be, `notApplied` says why, and the plan is written all the same and waits to be applied, from PBI-Ops or with `POST /api/v1/plans/{id}/apply`.

**Following a plan.** `GET /api/v1/plans/{id}` answers with its `status` (`Draft`, `Running`, `Paused`, `Succeeded`, `Failed` or `Cancelled`) and how many steps are `done`, `failed`, `skipped` and `pending`. A rollout that pauses after its first wave is continued by a person, on the plan's page in PBI-Ops; the host API has no way to do it.

**The same rules as on the Changes screen.** A plan written with a key is recorded as written by `key: <name of the key>`, and starting it goes through the same checks as a person pressing Apply: on a read-only connection it answers `423` with the same reason, and only one plan runs at a time. On a real Power BI estate applying needs the plan's confirmation text, as a person types it: the workspace's name, or `N workspaces`. Send it as `confirm`; the plan's `confirmationText` says what it is. A pipeline that always sends, say, `"40 workspaces"` stops when a rollout would reach more workspaces than that.

## Errors

Errors are problem documents (`application/problem+json`) with a `title` and often a `detail`. A request with invalid fields answers `400` with `errors` per field.

| Status | Meaning |
|---|---|
| 401 | No key, or a key that is wrong or revoked. |
| 403 | The key may only read and the route needs one that may manage. |
| 404 | No such customer, release or plan, or the report is not that customer's. |
| 409 | It clashes with what is there: a version that exists, an import or a plan that is running, a plan that has been started. |
| 423 | Locked on this connection. |
| 502 | Power BI refused an embed token or an export. The `title` says what it answered, and the `detail` says why when PBI-Ops knows. |
| 503 | Power BI could not answer right now. Try again; when Power BI asked for a wait, it is in the `Retry-After` header. |

## Requests that change something

A `POST` or `PUT` must carry a JSON body, even an empty one: `{}`. An upload carries the file instead. Every such request is in the audit log under the key's name.
