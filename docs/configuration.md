# Configuration

The server is configured through environment variables. A double underscore separates the parts of a name. Everything except the database connection has a default.

## Database

| Variable | Meaning |
|---|---|
| `ConnectionStrings__Fleet` | The PostgreSQL connection, for example `Host=db;Port=5432;Database=pbiops;Username=pbiops;Password=...`. Required. |

The server creates and upgrades its tables when it starts.

## First run and sign-in

| Variable | Default | Meaning |
|---|---|---|
| `Setup__Code` | A random code, printed in the log | The code that must be entered to create the owner account. Set it to choose the code yourself. |
| `Auth__AttemptsPerMinute` | `10` | Sign-in attempts allowed per address per minute. |
| `Auth__Oidc__Authority` | | The address of the OpenID Connect provider. Single sign-on is on when this and the client ID are set. |
| `Auth__Oidc__ClientId` | | The client ID PBI-Ops is registered with. |
| `Auth__Oidc__ClientSecret` | | The client secret. |
| `Auth__Oidc__DisplayName` | `single sign-on` | The name on the sign-in button. |
| `Auth__Oidc__AutoProvision` | | `Viewer` or `Operator`: create an account with that role for someone who signs in and is not on the team. Unset: refuse them. |

See [Signing in](signing-in.md).

## Connecting Power BI

| Variable | Default | Meaning |
|---|---|---|
| `PowerBi__AzureCli__Enabled` | `true` | Offer the Azure CLI sign-in of the machine that runs the server. Set to `false` where there is no Azure CLI, as in the container. |
| `PowerBi__ServicePrincipal__TenantId` | | Directory (tenant) ID of a service principal to read as. |
| `PowerBi__ServicePrincipal__ClientId` | | Its application (client) ID. |
| `PowerBi__ServicePrincipal__ClientSecret` | | Its client secret. All three must be set for the Connect step to offer it. |
| `PowerBi__ManagedIdentity__Enabled` | `false` | Offer the managed identity of the host. |
| `PowerBi__ManagedIdentity__ClientId` | | The client ID of a user-assigned managed identity. Leave unset for a system-assigned one. |

See [Connecting Power BI](connecting.md).

## Email

| Variable | Default | Meaning |
|---|---|---|
| `Email__Smtp__Host` | | The mail server. Email alerts can be sent once this and the sender are set. |
| `Email__Smtp__Port` | `587` | Its port. |
| `Email__Smtp__Security` | `StartTls` | `StartTls`, `Ssl` (encrypted from the first byte, usually port 465) or `None`. |
| `Email__Smtp__Username` | | The user name, when the mail server asks for one. |
| `Email__Smtp__Password` | | The password. |
| `Email__Smtp__From` | | The address messages are sent from. |

Email alerts use it. See [Alerts](alerts.md).

## Background work

| Variable | Default | Meaning |
|---|---|---|
| `Alerts__PollMilliseconds` | `5000` | How often the server looks for alert messages that are due. |
| `Webhooks__PollMilliseconds` | `5000` | How often the server looks for webhook deliveries that are due. |
| `Webhooks__AllowHttp` | `false` | Deliver to `http://` addresses. For development. |
| `Webhooks__AllowLoopback` | `false` | Deliver to the server's own machine. For development, or when the receiver runs next to PBI-Ops. |

## Changing Power BI

| Variable | Default | Meaning |
|---|---|---|
| `Writes__Mode` | `On` | The most any connection of this server may do. `On`: each connection's owner chooses. `ManagedOnly`: only workspaces PBI-Ops itself created can be changed, whatever a connection is set to. `Off`: the server only reads; no plan is applied, and no embed token or export is asked for. Any other value stops the server at start. |

See [Security model](security.md).

## Connecting other systems

| Variable | Default | Meaning |
|---|---|---|
| `Mcp__Enabled` | `true` | Whether the [MCP server](mcp.md) is served at `/api/v1/mcp`. It opens only to an API key. `false` leaves it out, and the address answers 404. |

## Hosting

The server's own address, and ASP.NET Core's own settings.

| Variable | Meaning |
|---|---|
| `PublicUrl` | The address people open PBI-Ops at, such as `https://fleet.example.com`. Alerts link back to it, and so does the MCP server when it sends someone to a plan's page. Unset: they carry no link. |
| `ASPNETCORE_HTTP_PORTS` | The port the server listens on. `8080` in the container. |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | Set to `true` behind a proxy that ends HTTPS, so the server knows the request came in over HTTPS. See [Operations](operations.md). |
| `Logging__LogLevel__Default` | How much is logged: `Information` by default. |
| `Metrics__Enabled` | `true` to serve Prometheus metrics at `/metrics`. Off by default. See [Operations](operations.md#metrics). |
| `Metrics__Token` | When set, a scrape of `/metrics` must send it as a bearer token. |

## Secrets

Give secrets (the database password, a client secret, the mail password) through your platform's secret store, not in a file in the repository. With Docker Compose that is an `.env` file kept out of version control, or Docker secrets; on Kubernetes a Secret; on Azure a Key Vault reference.
