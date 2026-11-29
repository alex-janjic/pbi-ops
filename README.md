<p align="center">
  <img src="docs/images/mark.svg" width="72" height="72" alt="">
</p>

<h1 align="center">PBI-Ops</h1>

<p align="center">
  <strong>The open-source control plane for Power BI at scale.</strong><br>
  Import, monitor, release to and repair hundreds of customers' Power BI workspaces from one place.
</p>

<p align="center">
  <a href="https://github.com/alex-janjic/pbi-ops/actions/workflows/ci.yml"><img src="https://github.com/alex-janjic/pbi-ops/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a>
  <a href="https://github.com/alex-janjic/pbi-ops/releases"><img src="https://img.shields.io/github/v/release/alex-janjic/pbi-ops?include_prereleases&style=flat-square&label=release" alt="Latest release"></a>
  <a href="https://github.com/alex-janjic/pbi-ops/stargazers"><img src="https://img.shields.io/github/stars/alex-janjic/pbi-ops?style=flat-square" alt="GitHub stars"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue?style=flat-square" alt="License: Apache-2.0"></a>
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-10_LTS-512BD4?style=flat-square" alt=".NET 10 LTS">
  <img src="https://img.shields.io/badge/React-19-149ECA?style=flat-square" alt="React 19">
  <img src="https://img.shields.io/badge/PostgreSQL-backed-336791?style=flat-square" alt="PostgreSQL">
  <img src="https://img.shields.io/badge/Docker-amd64_%7C_arm64-2496ED?style=flat-square" alt="Docker images for amd64 and arm64">
  <img src="https://img.shields.io/badge/Helm-chart-0F1689?style=flat-square" alt="Helm chart">
  <img src="https://img.shields.io/badge/status-1.0-2E7D32?style=flat-square" alt="Status: 1.0">
</p>

<p align="center">
  <a href="https://pbiops.app"><strong>pbiops.app</strong></a> &nbsp;•&nbsp;
  <a href="docs/getting-started.md">Getting started</a> &nbsp;•&nbsp;
  <a href="https://pbiops.app/docs">Documentation</a> &nbsp;•&nbsp;
  <a href="docs/security.md">Security model</a> &nbsp;•&nbsp;
  <a href="docs/host-api.md">Host API</a> &nbsp;•&nbsp;
  <a href="docs/cli.md">Command line</a> &nbsp;•&nbsp;
  <a href="docs/kubernetes.md">Kubernetes</a>
</p>

<br>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/fleet-dark.png">
  <img alt="The fleet overview: one cell per customer, coloured by health, and a table of the customers that need attention first." src="docs/images/fleet-light.png">
</picture>

<br>
<br>

Running Power BI for 500 customers is an operations problem, not a report-writing one. Every customer has its own workspace, its own copies of the standard reports, its own connections and its own refresh schedule, and Power BI's portal shows them one at a time.

PBI-Ops connects to your Power BI tenant, imports the whole estate in seconds, works out who your customers are from your workspace names, and shows the fleet as one picture: what is broken, what is missing, what is stale, and what nobody opens. When something has to change, it writes a **plan** you read step by step before anything happens: onboard a customer, roll a report out in waves, repair what the findings found, offboard.

It is built for SaaS providers and platform teams that embed Power BI for their customers, typically one workspace per customer. See it at **[pbiops.app](https://pbiops.app)**.

## 🚀 Try it in two minutes

You need Docker. No Power BI is needed to try it: the demo fleet is 500 invented customers shaped like a real estate, and nothing leaves your machine.

```bash
git clone https://github.com/alex-janjic/pbi-ops.git && cd pbi-ops
docker compose up
```

Open http://localhost:8080. The first visit creates the owner account, with the setup code the server prints in its log:

```bash
docker compose logs server | grep "Setup code"
```

Then choose **Explore the demo fleet**, or connect your own Power BI. On a developer machine where you are signed in with `az login`, connecting is one click; on a server, use a service principal or a managed identity. See [Connecting Power BI](docs/connecting.md).

## ✨ What it does

### Setup that reads your estate for you

Pick the capacities to read; nothing is preselected and nothing outside them is stored. The import reads workspaces, reports, semantic models, access, gateways, connections, lineage, refresh state and report usage, and the grid fills in one cell per workspace as it goes. PBI-Ops then proposes how workspace names map to customers, previews the result live as you change the rule, and waits for you to confirm it.

<table>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/images/setup-scope-dark.png">
        <img alt="Choosing what to read: the capacities PBI-Ops may read, each with its workspace count. Nothing is chosen until you choose it." src="docs/images/setup-scope-light.png">
      </picture>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/images/setup-import-dark.png">
        <img alt="The import: 560 workspaces, 50,641 reports and 12,729 semantic models read, every step reporting what it did." src="docs/images/setup-import-light.png">
      </picture>
    </td>
  </tr>
</table>

Starting from an empty capacity works too: you write the naming rule, declare the standard reports, and onboard the first customer. See [Getting started](docs/getting-started.md#starting-from-an-empty-power-bi).

### Every customer, and why it needs attention

Each customer has one page with its workspaces, semantic models and what they read from, reports, connections, access, refresh and findings, each linked to the item in Power BI. **Findings** list everything that needs attention across the fleet: failed refreshes, disabled schedules, missing standard reports, missing or duplicate connections, unusual access, data older than you promised. Most can be fixed by a repair plan written straight from the list.

<table>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/images/customer-dark.png">
        <img alt="A customer's page: its health, workspaces and semantic models with their last refresh and the database each reads from." src="docs/images/customer-light.png">
      </picture>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/images/findings-dark.png">
        <img alt="Findings: 18 critical, 531 warnings, each with its reason, a link into Power BI and a way to dismiss it." src="docs/images/findings-light.png">
      </picture>
    </td>
  </tr>
</table>

### A catalog worked out from what customers actually have

PBI-Ops finds your standard set from coverage: a report most customers have is standard, so the customers that lack it stand out. It shows how far versions have drifted apart, suggests **packs** for reports only some customers get, and turns a report one customer built for itself into a standard one.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/catalog-dark.png">
  <img alt="The catalog: the standard items across 495 customers, each with how many customers have it, how many lack it, and how far its versions have drifted." src="docs/images/catalog-light.png">
</picture>

### Changes you read before they happen

Upload a release of a paginated report (`.rdl`) or a Power BI report (`.pbix`), and PBI-Ops says what changed since the last one and checks it before it goes out. A rollout is written as a plan: every step, in waves, with a stop after the first wave for a person to look. Nothing is done until someone applies it, plans that remove something wait for a second person, and a rollout can be taken back.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/rollout-dark.png">
  <img alt="A draft rollout of a report to 500 customers in six waves: what to know before applying, and every step, none done yet." src="docs/images/rollout-light.png">
</picture>

Onboarding a customer is a plan too: its workspaces, access, gateway connections and every standard report, named by your rule. So are repair and offboarding. Environments let a release go to UAT first and be promoted to production. See [Changes](docs/changes.md).

### Fresh data, the reports nobody opens, and subscriptions that stopped

Promise how fresh each customer's data is, per customer or per semantic model, and see where the promise is kept and which model holds a customer back. Usage counts how often each report is opened, from Power BI's activity log and from PBI-Ops's own embeds and exports; only counts are kept, never who opened what. And the email subscriptions people set up in Power BI on customers' reports are read too, so a subscription whose owner lost access, or that has ended, is found before a customer asks why their statement stopped arriving. See [Subscriptions](docs/subscriptions.md).

<table>
  <tr>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/images/refresh-dark.png">
        <img alt="Freshness: 419 customers within the 24-hour promise, 65 older than promised, each with the model that holds it back." src="docs/images/refresh-light.png">
      </picture>
    </td>
    <td width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/images/usage-dark.png">
        <img alt="Usage: reports opened per day over four weeks, and the standard reports nobody opens." src="docs/images/usage-light.png">
      </picture>
    </td>
  </tr>
</table>

### Built in to your product and your pipeline

Your product asks PBI-Ops for the report to show and an embed token for it, instead of keeping Power BI IDs in its own database:

```bash
curl -X POST "$PBIOPS_URL/api/v1/customers/contoso/reports/$REPORT_ID/embed-token" \
  -H "Authorization: Bearer $PBIOPS_API_KEY" -H "Content-Type: application/json" \
  -d '{ "username": "someone@contoso.example", "roles": ["Sales"] }'
```

A build pipeline publishes a report without anyone opening PBI-Ops, with the `pbi-ops` command line or the GitHub Action:

```yaml
- uses: alex-janjic/pbi-ops/.github/actions/publish@<version>
  with:
    url: https://fleet.example.com
    api-key: ${{ secrets.PBIOPS_API_KEY }}
    file: build/Statement.rdl
    version: ${{ github.run_number }}
    environment: UAT
    apply: true
```

Webhooks tell other systems when an import finishes, a customer appears or goes, a finding opens or a plan finishes.

Your own AI assistant connects through the MCP server at `/api/v1/mcp`, with an API key. It can read the fleet and write a plan; applying one asks you in your client first, and the assistant cannot answer for you.

See the [Host API](docs/host-api.md), [Command line](docs/cli.md), [Webhooks](docs/webhooks.md) and [MCP server](docs/mcp.md).

## 🔒 Safe by design

PBI-Ops holds the keys to every customer's reports, so it is built to be trusted with them.

- **Allow-listed requests.** Every request to Microsoft leaves through one guard with a list of exact routes. Anything else is refused before it is sent, and tests fail if that stops being true.
- **An API receipt.** Every request PBI-Ops makes, or refuses to make, is listed on screen: time, route and answer. Never a body or a token.
- **Only what you put in scope.** Capacities you did not choose are never read or stored.
- **You decide how far it may go.** Each connection is *read only*, *change only what PBI-Ops creates*, or *read and change*. Whoever runs the server can narrow that further with one setting.
- **Changes only through plans.** Nothing changes in the background. In a real tenant, whoever applies a plan types what it changes, and steps that remove something are counted first. An AI assistant connected through MCP is held to the same: it writes the plan, and a person confirms it.
- **One place that can write.** The code that changes Power BI is one assembly with its own guard, checked against the scope of each plan.
- **Accountable.** Owner, operator and viewer roles, single sign-on, a second person for removals, and an audit log of every action, by people and by API keys.

Read the full [security model](docs/security.md).

## 🧭 Everything at a glance

**Estate** &nbsp; workspaces · reports (paginated and Power BI) · semantic models · lineage · gateways and connections · access · refresh state · usage · subscriptions in Power BI<br>
**Understand** &nbsp; customers from naming rules · health per customer · findings · standard catalog · version drift · packs · freshness promises · expected customers<br>
**Change** &nbsp; onboarding · releases and rollouts in waves · promotion between environments · repair · offboarding · second-person approval · rights checked before applying<br>
**Integrate** &nbsp; host API with keys · embed tokens · exports · report parameters · webhooks · Teams and email alerts · command line · GitHub Action · MCP server for your own AI<br>
**Operate** &nbsp; Docker image · Helm chart · health endpoints · Prometheus metrics · single sign-on · several tenants in one installation · audit log

## 🏗️ How it fits together

```mermaid
flowchart LR
  you([Operators]) --> ui[Admin UI]
  product([Your product]) -->|host API, API key| server
  pipeline([Build pipeline]) -->|CLI or GitHub Action| server
  ai([Your AI assistant]) -->|MCP, API key| server
  ui --> server[PBI-Ops server<br/>API · imports · plans]
  server --> db[(PostgreSQL)]
  server -->|allow-listed requests only| pbi[Power BI and Fabric REST APIs]
  server -.->|webhooks, alerts| out([Your systems, Teams, email])
```

One server process and PostgreSQL. The server holds the REST API, the background work and the admin UI; it runs as a container, on Kubernetes with the [Helm chart](docs/kubernetes.md), or from source. It connects to Power BI with your Azure CLI sign-in on a developer machine, a service principal, or a managed or workload identity.

## 📚 Documentation

| Guide | What it covers |
|---|---|
| [Getting started](docs/getting-started.md) | Running PBI-Ops, the first-run setup, and the demo fleet. |
| [Connecting Power BI](docs/connecting.md) | The ways to connect, what each needs in Microsoft Entra ID and the Fabric admin portal. |
| [Security model](docs/security.md) | What PBI-Ops can and cannot do in your tenant, and how that is enforced. |
| [Changes](docs/changes.md) | Plans, releases, rollouts in waves, environments, packs, repair and offboarding. |
| [Host API](docs/host-api.md) | Customers, reports, embed tokens, exports, and publishing from a pipeline. |
| [MCP server](docs/mcp.md) | Connecting your own AI assistant, and how applying a plan asks you first. |
| [Operations](docs/operations.md) | HTTPS, backups, upgrades, health, metrics, limits and logs. |

Read them all on the site at **[pbiops.app/docs](https://pbiops.app/docs)**. The [documentation index](docs/README.md) lists the rest: tenants, signing in, webhooks, freshness, usage, subscriptions, alerts, the command line, configuration and Kubernetes.

## 🛠️ Develop

You need the .NET 10 SDK, Node 26 and Docker.

```bash
npm install
npm run dev:db        # PostgreSQL on localhost:54329
npm run dev:server    # API on http://localhost:5080
npm run dev           # admin UI on http://localhost:5173
```

On a new database the server log shows a line with `Setup code`. Enter that code on the setup screen to create the owner account. To connect your own Power BI while developing, sign in with `az login` on the machine that runs the server.

| Command | What it does |
|---|---|
| `npm run test:server` | Server tests. They start their own PostgreSQL container. |
| `npm run test:e2e` | Browser tests, from the first run to every screen, on the demo fleet. They need `npm run dev:db`, and use their own database and ports. |
| `npm run typecheck` | Type-checks every web package. |
| `npm run build` | Builds every web package. |
| `npm run generate:api` | Rebuilds the server and regenerates the typed API client. Run it after changing an endpoint. |
| `npm run screenshots --workspace @pbi-ops/web` | Takes the screenshots in this README again, on the demo fleet. Needs `npm run dev:db`. |
| `npm run dev:site` | The landing page on http://localhost:5174. |

<details>
<summary><strong>Repository layout</strong></summary>

| Path | What lives there |
|---|---|
| `apps/server` | ASP.NET Core host: REST API, background work, serves the admin UI. |
| `apps/cli` | The `pbi-ops` command line. It talks to a PBI-Ops server only. |
| `apps/web` | Admin UI (React). The design system styleguide is at `/styleguide`. |
| `apps/site` | Landing page. |
| `src/PbiOps.Core` | Entities and rules. |
| `src/PbiOps.Data` | PostgreSQL access and migrations. |
| `src/PbiOps.PowerBi` | The guarded pipeline to Microsoft: route allow-list, API receipt, rate budget, snapshots. |
| `src/PbiOps.Simulator` | The demo fleet: 500 invented customers shaped like a real estate. |
| `src/PbiOps.Writes` | The only code that can change a Power BI estate. One class in the server reaches it, and every request it sends passes its guard. See its `WRITES.md`. |
| `deploy/helm` | The Helm chart. |
| `docs` | The documentation. |
| `packages/ui` | Design system: tokens, components, motion. See `DESIGN.md`. |
| `packages/api-client` | TypeScript client generated from the server's OpenAPI document. |
| `tests/PbiOps.Tests` | Server tests. |

</details>

<details>
<summary><strong>Versions</strong></summary>

Every dependency is pinned to its latest stable release, in `Directory.Packages.props` and the `package.json` files. Two deliberate holds:

- The server targets .NET 10 (long-term support), so ASP.NET Core, EF Core and the PostgreSQL provider stay on their latest 10.0.x releases.
- `packages/api-client` uses TypeScript 5 for code generation only, because the generator requires it. Everything else type-checks with TypeScript 7.

</details>

## 🤝 Contributing

Issues and pull requests are welcome. **Report an issue**, at the bottom of the app's rail, opens a short form on GitHub with your version filled in. Before a larger change, open an issue to talk it through. Every pull request runs the server tests, the browser tests, the type checks and the Helm chart check.

Found a way to make PBI-Ops send something to Microsoft that is not on its route lists, or change something without a plan being applied? Please report it privately first, through GitHub's **Report a vulnerability** button; see [SECURITY.md](SECURITY.md).

## ⭐ Like it?

If PBI-Ops saves you from clicking through the Power BI portal one customer at a time, give the repository a star. It helps other teams running Power BI at scale find it.

## License

PBI-Ops is open source under the [Apache License 2.0](LICENSE).

PBI-Ops is an independent project and is not affiliated with Microsoft. Power BI, Microsoft Fabric and Microsoft Entra are trademarks of Microsoft.
