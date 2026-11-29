# Connecting Power BI

PBI-Ops works with your Power BI through Microsoft's REST APIs. It needs an identity to work as. There are four ways to give it one; the Connect step of the setup offers the ones this server can use.

| Way | For | What it needs |
|---|---|---|
| Azure CLI sign-in | Trying it out on your own machine | `az login` on the machine that runs the server |
| Service principal | Servers and containers | An app registration and a few tenant settings |
| Managed identity | Hosting on Azure | A managed identity on the host, and the same tenant settings |
| Demo fleet | No Power BI at hand | Nothing |

Whichever you choose, importing only reads. Whether PBI-Ops may also change anything is a separate choice, made in the next step of the setup and changed on the System screen: see [What PBI-Ops may do](#what-pbi-ops-may-do).

## Azure CLI sign-in

Sign in on the machine that runs the server:

```bash
az login
```

The Connect step then shows "Continue as" with that account. PBI-Ops reads what that account can read, and can change what that account can change; an account that is a Fabric administrator sees the whole tenant. Nothing is stored: the server asks the Azure CLI for a token when it needs one.

The container image holds no Azure CLI, so this way is for a server started with `npm run dev:server` or `dotnet run`.

A person's sign-in cannot do everything a service principal can: Power BI issues an embed token for a paginated report only to a service principal. See [Host API](host-api.md#showing-a-report).

## Service principal

PBI-Ops works as an application you register, with only the rights you give it.

To read:

1. In Microsoft Entra ID, register an application and create a client secret for it. Give the application no API permissions for Power BI: Microsoft refuses the read-only admin APIs to an application that has any that need admin consent.
2. Create a security group and add the application to it.
3. In the Fabric admin portal, under tenant settings, enable these for that group:
   - **Service principals can call Fabric public APIs**
   - **Service principals can access read-only admin APIs**
4. Add the application to the gateways and connections it should see, as a user of the connection. Without this PBI-Ops still imports everything else, and the connection check says that connections cannot be read.

To apply changes as well, the application needs the rights for what it is asked to do. PBI-Ops asks for nothing in advance; a step that lacks a right fails with what Power BI answered, and the plan can be continued once the right is there.

| To | The application needs |
|---|---|
| Create a customer's workspace | The tenant setting **Service principals can create workspaces, connections, and deployment pipelines**, for the same group |
| Put a workspace on a capacity | Admin rights or assign permissions on that capacity |
| Publish to, change access of, or delete a workspace that exists already | To be an admin of that workspace. A workspace it created itself it already is admin of |
| Create connections on a gateway and point reports at them | Admin permissions on that gateway |
| Embed tokens | The tenant setting **Embed content in apps**, and to be a member or admin of the workspace |

The names are the ones Microsoft uses in the admin portal at the time of writing; it has renamed these settings before.

Then give PBI-Ops the three values, in one of two ways.

**In the server's configuration** (recommended for containers). The secret stays in your secret store and PBI-Ops stores nothing:

```yaml
environment:
  PowerBi__ServicePrincipal__TenantId: "<directory (tenant) ID>"
  PowerBi__ServicePrincipal__ClientId: "<application (client) ID>"
  PowerBi__ServicePrincipal__ClientSecret: "<client secret>"
```

The Connect step then shows "Connect with this service principal".

**Typed into the Connect step.** PBI-Ops stores the secret encrypted in its database, with a key that never leaves the installation. It is never shown again and never returned by the API.

A service principal that is only allowed the read-only admin APIs, and is a member of no workspace, cannot change anything in the tenant, whatever any software asks of it. That makes it the safest identity for an installation that is meant only to read.

## Managed identity

On Azure (App Service, Container Apps, a virtual machine, Kubernetes with workload identity) the server can read as the host's managed identity, with no secret anywhere.

```yaml
environment:
  PowerBi__ManagedIdentity__Enabled: "true"
  # Only for a user-assigned identity:
  PowerBi__ManagedIdentity__ClientId: "<client ID of the identity>"
```

Add the managed identity to the security group from the service principal steps above, so the tenant settings apply to it, and give it the same rights. The Connect step then shows "This server's managed identity".

## What PBI-Ops may do

A connection has a mode. The owner chooses it in the Scope step of the setup and can change it on the System screen.

| Mode | What it means |
|---|---|
| Read and change (`ReadWrite`) | PBI-Ops can change what is in the capacities in scope, and only by a plan that someone reads first and applies. What a new connection starts with. |
| Change only what PBI-Ops creates (`ManagedOnly`) | PBI-Ops can create workspaces and work in those. Every workspace that was there before is refused, and so is every gateway. A careful way to start on an estate that is already in use. |
| Read only (`ReadOnly`) | Plans can be written and read, not applied. Embed tokens and exports are off. |

Separately, an owner chooses on the System screen whether imports read Power BI's activity log for [Usage](usage.md). It is on unless switched off, and only counts are kept.

Whoever runs the server can hold every connection back, whatever its owner chose, with `Writes__Mode`: see [Configuration](configuration.md#changing-power-bi). An installation that was connected before PBI-Ops could apply changes stays read-only until its owner chooses otherwise.

## Changing how PBI-Ops signs in

An installation that was set up with a person's Azure CLI sign-in can move to a service principal later, and a service principal's secret can be replaced, without disconnecting. On the System screen an owner chooses **Change sign-in**. The new identity must belong to the same tenant, must be able to sign in, and must see every capacity in scope; then it takes over. Everything imported, the scope, the naming rule and the mode stay as they are.

## The connection check

After connecting, PBI-Ops checks what the identity can do and shows it part by part: signing in, listing capacities, listing workspaces with their reports, models and access, listing gateways, and listing connections. A part that does not work says why and what to change, for example which tenant setting is off. The check sends a handful of read requests and can be run again at any time from the System screen. It checks reading only: whether the identity may make a particular change shows when a plan is applied.

## Disconnecting

Disconnecting removes the connection and what was imported through it from PBI-Ops. Nothing in Power BI is touched. A stored client secret is deleted with it.
