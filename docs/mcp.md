# MCP server

PBI-Ops has an MCP server, so you can connect your own AI assistant to it. The assistant can read the fleet, write a plan, and ask you to apply it. MCP, the Model Context Protocol, is the open standard AI clients use to reach tools.

It talks only to PBI-Ops, with the same code the screens and the [host API](host-api.md) use. It never talks to Power BI itself, so it can do nothing the server would not do for the key it is given. PBI-Ops has no AI of its own and sends nothing to one: the assistant is yours, and so is the choice to connect it.

## Connect a client

The server is at `/api/v1/mcp` on your PBI-Ops address, over Streamable HTTP. It is signed in to with an API key, which an owner creates on the Integrations screen; see [Keys](host-api.md#keys).

Most clients take a server as a block like this one. The names of the fields differ a little from client to client:

```json
{
  "mcpServers": {
    "pbi-ops": {
      "type": "http",
      "url": "https://fleet.example.com/api/v1/mcp",
      "headers": { "Authorization": "Bearer pbiops_..." }
    }
  }
}
```

In Claude Code:

```bash
claude mcp add --transport http pbi-ops https://fleet.example.com/api/v1/mcp --header "Authorization: Bearer pbiops_..."
```

Give the assistant a key of its own and name the key after it: plans it writes are recorded as written by `key: <the key's name>`, and so are its lines in the audit log. A key works in the tenant it was created in and no other; see [More than one tenant](tenants.md).

Use an `https://` address. The key travels with every request.

## What it can do

| Tool | A key that may | What it does |
|---|---|---|
| `get_status` | Read | Whether PBI-Ops is connected, and how fresh what it knows is. |
| `list_customers`, `get_customer` | Read | Customers with their health, workspaces, reports, packs and freshness. |
| `list_findings` | Read | What needs attention, for the fleet or one customer. |
| `list_packs` | Read | The packs and what is in them. |
| `get_latest_import` | Read | The most recent import and how far it has got. |
| `list_releases`, `get_release` | Read | The uploaded releases, what changed in one, and what was checked before a rollout. |
| `list_plans`, `get_plan` | Read | Plans, with every step and how far each has got. |
| `get_plan_options` | Read | What a new customer would be given: prefixes, capacities, connections, access and packs. |
| `start_import` | Manage | Reads the fleet from Power BI again. |
| `set_customer_packs` | Manage | Says which packs a customer has. Nothing in Power BI is changed. |
| `write_plan` | Manage | Writes a plan of any kind: onboard, offboard, rollout, rebind, repair or rollback. Nothing is changed. |
| `apply_plan` | Manage | Asks you to confirm, then starts a plan. |

A key that may only read is not shown the last four tools, and is refused if it calls one.

Everything is read from the last import, as on the screens.

A key that may manage can write every kind of plan here. Through the host API a key writes rollouts only.

## Applying a plan asks you

A plan is the preview: writing one changes nothing, and it waits in PBI-Ops as a draft that anyone on the team can read. See [Changes](changes.md).

When the assistant calls `apply_plan`, PBI-Ops does not start the plan. It asks **you**, through your client, with what MCP calls elicitation: a prompt that says what the plan is, how many steps it has, how many of them remove something and how many customers it reaches.

- On the demo fleet you tick a box to go on.
- On a real Power BI estate you type what the plan changes: the workspace's name, or `2 workspaces` when it changes several. This is the same text the Changes screen asks for.

Decline, close the prompt or type something else, and nothing is changed. The plan stays as it was.

The confirmation is not something the assistant can send. `apply_plan` takes the plan's ID and nothing else, so a model cannot confirm on your behalf, and a client that cannot show the prompt cannot apply a plan at all: the tool says so and points to the plan's page in PBI-Ops. Set `PublicUrl` and it gives the link; see [Configuration](configuration.md#hosting).

One more question is asked this way. Where customers live in more than one environment and a rollout names none, `write_plan` asks you which environment the release goes to.

## What stays in PBI-Ops

Every rule that holds on the Changes screen holds here, because a plan is written and started the same way.

- **A read-only connection stays read-only.** No plan is applied, and you are not asked. See [What PBI-Ops may do](connecting.md#what-pbi-ops-may-do).
- **A second person is still a second person.** Where an owner requires one, the plan waits for someone on the team to approve it on its page. A key cannot approve a plan. See [A second person](signing-in.md#a-second-person).
- **Passwords never pass through an AI client.** A plan that creates a connection needs that connection's username and password when it is applied. Such a plan can be written here, and is applied by a person on its page in PBI-Ops.
- **Continuing, cancelling and deleting a plan** are done on its page.
- **Files stay out.** Uploading a release, exporting a report and embed tokens are for the [command line](cli.md) and the [host API](host-api.md).
- **The team, keys, webhooks and what a connection may do** are for owners, signed in.

## The audit log

Every call to a tool that can change something is written to the [audit log](signing-in.md#the-audit-log) under the key's name: `McpWritePlan`, `McpApplyPlan`, `McpStartImport`, `McpSetCustomerPacks`, each with whether it went through. Reading is not logged, and neither is the question put to you; the call that carries your answer is.

## Clients and protocol versions

The server speaks the current revision of the protocol, 2026-07-28, and the revisions before it. A client needs to support elicitation to apply a plan; one that does not can still read and write plans.

## Switching it off

The MCP server is on by default and opens to nobody without a key. To leave it out altogether, start the server with `Mcp__Enabled=false`. The address then answers 404.
