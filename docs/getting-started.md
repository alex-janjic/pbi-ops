# Getting started

PBI-Ops is two containers: the server, which holds the API and the admin UI, and PostgreSQL.

## Run it

You need Docker. From a clone of the repository:

```bash
docker compose up
```

This builds the server from source. Each release is also published as a container image, `ghcr.io/alex-janjic/pbi-ops:<version>`, for both amd64 and arm64; to run that instead, replace the `build:` part of the `server` service in `docker-compose.yml` with `image:` and that name.

Open http://localhost:8080. A new installation always opens the setup.

## Setup

1. **Owner account.** Enter an email address and a password, and the setup code. The server prints the code in its log when it starts on an empty database, so only someone who can read the log can claim a new installation:

   ```bash
   docker compose logs server | grep "Setup code"
   ```

2. **Connect.** Choose how PBI-Ops reads your Power BI, or choose the demo fleet. See [Connecting Power BI](connecting.md).
3. **Scope.** Choose the capacities PBI-Ops may read. Nothing is preselected. Capacities you do not choose are never read or stored. For your own Power BI you also choose what PBI-Ops may do there: read and change, change only what it creates, or read only.
4. **Import.** PBI-Ops reads workspaces, reports, semantic models, access, gateways, connections and refresh state. The grid fills in one cell per workspace.
5. **Review.** PBI-Ops proposes how workspace names map to customers. Change the rule until the preview is right, then confirm it.

After that the fleet overview opens.

## Starting from an empty Power BI

You do not need an estate to begin with. Setup works the same on a capacity that holds nothing, or one whose workspaces follow no pattern, and PBI-Ops then builds the fleet with you instead of reading one.

1. **Scope.** Choose the capacity your customers' workspaces should go on. A capacity with 0 workspaces can be chosen like any other.
2. **Import.** It finds nothing and says so. That is a result, not a failure.
3. **Name your workspaces.** With no names to read a pattern from, you write the rule: what a workspace name starts with, for example `ACME-PROD-`. Add a start for each environment you keep apart. Type a customer name to see the workspace names it gives. Nothing is created by this.

   If the capacity already holds workspaces that are not customers, the same screen lets you set a start that none of them has. They stay imported and belong to no customer.

The fleet overview then shows three steps in place of an empty table:

1. **Name your workspaces.** Done in setup; it can be changed.
2. **Add your standard reports.** On the Catalog screen, choose **Add a report**, pick the `.rdl` or `.pbix` file and leave **Make it standard** ticked. There is no customer to work the standard set out from, so a report is standard because you say so.
3. **Onboard your first customer.** Give its name and say who can open its workspaces: a user by email address, a group or an application by its object ID. PBI-Ops writes the plan: the workspace, the access, and each standard report. You read it, then apply it. See [Changes](changes.md).

**Connections** need one more thing said, because there is no customer to learn from how they are made. On the Connections screen, an owner puts the gateway in scope ("Choose gateways"), and you write down each kind of connection a customer gets: how its name ends, its type, the gateway, and where it points, with `{customer}` where the customer's name goes. From then on onboarding creates them, for the first customer too, and points the reports at them. Without that, the first customer's reports are published without being pointed at a connection. See [Changes](changes.md#how-connections-are-made).

From the second customer on, onboarding follows the fleet: the access the first one was given is offered as the usual one, and the standard set is what your customers have.

## The demo fleet

Choosing "Explore a demo fleet" needs no Power BI. It is an invented estate shaped like a real one, held in the server's memory. It has two filled capacities and one empty one, `demo-empty`: put only that one in scope to try starting from nothing. Everything works in it, and nothing you do there reaches Power BI: applying a plan, rolling out a release, embed tokens and exports. Use it to see what PBI-Ops does before pointing it at your own tenant.

## What you see after setup

| Screen | What it is for |
|---|---|
| Fleet | One cell per customer, coloured by health. Search and filter; open a customer. |
| Catalog | The reports and models every customer is meant to have, who lacks one, and the releases you have uploaded. |
| Connections | Gateways and connections, which customer each belongs to, and which are missing, duplicated or unused. |
| Refresh | The last refresh of every model, failures and switched-off schedules. |
| Access | Who has which role on which workspace, and where that differs from the usual. |
| Findings | Everything that needs attention, each with its reason. |
| Changes | Plans to onboard, roll out, repair, rebind and offboard. See [Changes](changes.md). |
| Subscriptions | The email subscriptions people set up in Power BI on your customers' reports, and which will not arrive. See [Subscriptions](subscriptions.md). |
| Integrations | API keys, webhooks and the list of expected customers. |
| Team, Audit log | Who may sign in, and who did what. See [Signing in](signing-in.md). |
| Imports | Every import with what each part did. |
| API receipt | Every request that was sent to Microsoft: when, which route, and how it was answered. |
| System | The connection, the connection check, and disconnecting. |

## Develop

You need the .NET 10 SDK, Node 26 and Docker.

```bash
npm install
npm run dev:db        # PostgreSQL on localhost:54329
npm run dev:server    # API on http://localhost:5080
npm run dev           # admin UI on http://localhost:5173
```

The server log shows the setup code on a new database. The commands for testing are in the [README](../README.md).
