# PbiOps.Writes

The only code in PBI-Ops that can change a Power BI estate.

## How it is fenced in

Changing Power BI is part of the product: the server is built with this
assembly. What keeps a change from going further than it was meant to is how
the assembly is reached and what every request has to pass:

1. **One class in the server names it.** `apps/server/Changes/RealWrites.cs`
   decides what a connection may change and is the only code that asks this
   assembly for anything. Nothing that reads references it.
2. **There is one door.** `WriteAssembly` is the only public way to a writer.
   It takes a `WritePermit`, which becomes the scope the guard checks every
   request against. `PowerBiFleetWriter` itself has one constructor; it is
   `internal`.
3. **Every request passes the guard.** `WriteRouteAllowlist` is a fixed list of
   exact routes. A request that is not on it, or that names a workspace,
   gateway or capacity outside the scope, is refused before it is sent.

`tests/PbiOps.Tests/Writes/WriteLockTests.cs` fails if any of this stops
being true, and holds the list of routes so that adding one is a visible change.

## Who decides what may be changed

Two things, and the narrower counts:

- **The connection's mode**, chosen by its owner: `ReadWrite`, `ManagedOnly`
  or `ReadOnly`. A new connection starts as `ReadWrite`; one that was stored
  before changes existed stays `ReadOnly` until its owner says otherwise.
- **`Writes__Mode`**, set by whoever runs the server: `On` (the default),
  `ManagedOnly` or `Off`. A value that is not one of the three stops the server
  at start.

What that means for the permit `RealWrites` hands over:

| In effect | Workspaces in scope | Gateways in scope |
|---|---|---|
| `ReadOnly` | No writer exists. The API answers `423 Locked`. | |
| `ManagedOnly` | The ones PBI-Ops created, on record in `managed_workspace` | None |
| `ReadWrite` | Those, and every workspace imported from a capacity in scope | The ones those workspaces use |

In every mode a new workspace can only be put on a capacity in scope, and a
workspace PBI-Ops creates is put on record the moment it exists.

In `ManagedOnly`:

- **A workspace is never taken over by name.** If one exists under the name a
  plan wants to create and PBI-Ops did not create it, it is left alone.
- **No gateway is in scope.** Connections cannot be created, deleted or bound.

In both modes that change something:

- **A plan that reaches further is refused before its first step**, with the
  reason, and again by the runner should one be running anyway.
- **Applying asks for what the plan changes**, typed by whoever applies it: the
  workspace's name, or how many workspaces.
- Embed tokens and exports are open for the same workspaces only.
- The identity is the connection's own, whatever kind it is. PBI-Ops has no
  rights the identity does not have.

`tests/PbiOps.Tests/Writes/ManagedWritesTests.cs` runs the whole of it
against a stand-in for Power BI: a customer is set up, published to, shown,
exported and removed with the workspace that was there before never named in a
request; then the same estate with changes allowed, narrowed and switched off.

## What it does

`PowerBiFleetWriter` carries out the operations in
`PbiOps.Core/Changes/Operations.cs` through Microsoft's SDK. Every request
passes, in order:

- **the receipt**, which records what was sent or refused, by route name, with
  no address, body or token;
- **the write guard**, which refuses anything not on `WriteRouteAllowlist` and
  anything that names a workspace, gateway or capacity outside the write scope.

The write scope is what the permit says and nothing else, plus any workspace
the writer itself creates.

Every operation is safe to repeat: "create" means "make sure it exists",
"delete" means "make sure it is gone". A plan interrupted half-way is continued
by running the interrupted step again.

A connection's credential is encrypted with the gateway's public key before it
leaves (`GatewayCredentialEncryptor`). It is given when a plan is applied, held
in memory for that run and never stored.

## One question about rights

`PowerBiFleetWriter` also answers a question that only this side can ask:
whether the identity administers a gateway (`IRightsProbe`). It asks for the
gateway, `GET gateways/{gw}`, a route the writer already needs, and reads the
answer: Power BI hands a gateway over only to an admin of it. It comes through
the same door with the same permit, so a gateway outside the scope is refused
by the guard and never asked about. It changes nothing, and adds no route.

## Embed tokens and exports

`PowerBiHostActions` comes through the same door. It asks Power BI for an embed
token for one report, and for a report as a file. Neither changes anything in
Power BI, but neither is a read: each makes Power BI do something. Its requests
pass a guard with an allow-list of its own, `HostRouteAllowlist`, four routes
long. What hands out tokens cannot change anything, and a writer carrying out a
plan cannot ask for a token.

## Still to be decided

One thing is still to be decided before connections are created for real, and
is marked in the code: how a paginated report's data sources are named when
they are pointed at a connection. The privacy level of a connection is no
longer one: a way of making connections that the operator wrote down carries
it, and one learned from the fleet uses Power BI's own default.
