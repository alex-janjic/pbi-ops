# Operations

## HTTPS

The server speaks plain HTTP on port 8080 and expects a reverse proxy or a platform ingress in front of it that ends HTTPS. Do not expose port 8080 to a network you do not trust: sign-in sends a password.

Behind such a proxy, set:

```yaml
environment:
  ASPNETCORE_FORWARDEDHEADERS_ENABLED: "true"
```

The server then trusts the proxy's `X-Forwarded-Proto` and `X-Forwarded-For` headers. With that it marks the session cookie as secure, builds single sign-on redirect addresses with `https`, and limits sign-in attempts per real client address instead of per proxy. Make sure the server can only be reached through the proxy, since anyone who can reach it directly could send those headers themselves.

The Compose file in the repository binds the server to `127.0.0.1`, so it is reachable from the machine itself only until you put something in front of it.

## The database

Everything PBI-Ops knows is in its PostgreSQL database: what was imported, what you decided, operators, keys, the audit log, and the keys that protect sessions and stored secrets. There is nothing else to keep.

**Back it up** like any PostgreSQL database:

```bash
docker compose exec -T db pg_dump -U pbiops -d pbiops --format=custom > pbiops.dump
```

Restoring that file into an empty database restores the installation, including sign-ins and stored secrets. Treat the backup as a secret.

Set `PBIOPS_DB_PASSWORD` before the first start of the Compose file for anything that is not your own machine. The default password is for local use.

What was imported can always be read again from Power BI. What cannot be recreated is what you decided: the naming rule, catalog rulings, dismissed findings, releases, plans, the team and the audit log.

## Upgrading

Back up first. Then start the new version: with the published image, change the tag and start it; from a clone, `git pull` and `docker compose up --build`. The server upgrades its tables when it starts, before it serves anything.

## Health

Two addresses need no sign-in and say no more than whether, and in a sentence why not:

| Address | Answers `200` when | Use it for |
|---|---|---|
| `/health/live` | The process is up. | Restarting a server that hangs. A database that is down does not make it fail, because a restart would not help. |
| `/health/ready` | The database answers and every upgrade of its tables is applied. Otherwise `503`. | Sending traffic: a load balancer, or Kubernetes' readiness probe. |

`GET /api/status` still answers too, with the version and whether setup is finished.

## Metrics

With `Metrics__Enabled=true` the server serves Prometheus metrics at `/metrics`. They are counts, never a name: customers, workspaces, reports and models; customers by health and by freshness; open findings by severity; the last import's time, length and outcome; plans by status; requests to Microsoft in the last hour per route next to PBI-Ops's own hourly limit for it; webhook and alert deliveries waiting or given up; days of the activity log read; Power BI subscriptions by state.

They count every [tenant](tenants.md) together; `pbiops_tenants` says how many there are. They are read from the database when scraped, at most every 30 seconds. `pbiops_metrics_read_failed` is `1` when the last read failed and earlier values are served.

`/metrics` needs no sign-in. Set `Metrics__Token` to ask a scrape for a bearer token, or keep the address off the public network.

Worth alerting on:

- `pbiops_last_import_timestamp_seconds` older than you import, or `pbiops_last_import_status{status="failed"} == 1`;
- `pbiops_microsoft_requests_last_hour` near `pbiops_microsoft_budget_per_hour` for a route, or any with `outcome="over_budget"`;
- any `pbiops_microsoft_requests_last_hour{outcome="refused"}`: something asked for a request the allow-list does not allow;
- `pbiops_deliveries{state="given_up"}` above zero.

## How much it asks of Microsoft

Microsoft limits some of the APIs PBI-Ops reads for the whole tenant. The workspace inventory, for example, allows 50 requests an hour across everything in your organisation that uses it.

PBI-Ops stays well below those limits with a budget of its own per route, counted from the requests on record in the database, so it holds across restarts. It never imports on start-up. If Microsoft asks it to wait, it stops asking until then and the import says so. An import of a few hundred workspaces is a handful of requests. The activity log is the exception: about 25 requests per day read, so the first four weeks are read over several imports; see [Usage](usage.md#reading-the-activity-log).

The API receipt screen lists every request that was sent.

## Logs

The server logs to standard output. At the default level that is one line for things that matter: a sign-in that was refused, an import with its counts, a plan that stopped, a delivery that was given up. The setup code is logged at start for as long as there is no owner.

Passwords, keys, tokens and request bodies are not logged.

## Kubernetes

A Helm chart is in `deploy/helm/pbi-ops`. See [Kubernetes](kubernetes.md).

## More than one server

Run one server per database. Running several against one database is not tested and not supported yet.

## Limits worth knowing

| Thing | Limit |
|---|---|
| Webhook answer time | 10 seconds |
| Webhook attempts | 6 over about 15 hours |
| Session length | 12 hours from the last use |
| Embed token lifetime | 1 to 1440 minutes |
