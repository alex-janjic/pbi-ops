# PBI-Ops documentation

| Guide | What it covers |
|---|---|
| [Getting started](getting-started.md) | Running PBI-Ops, the first-run setup, and the demo fleet. |
| [Connecting Power BI](connecting.md) | The four ways to connect, what each needs in Microsoft Entra ID and the Fabric admin portal, and the connection check. |
| [Security model](security.md) | What PBI-Ops can and cannot do in your tenant, how reading is enforced, and how far it may change anything. |
| [More than one tenant](tenants.md) | Several Power BI tenants in one installation: what each has of its own, adding one, and API keys per tenant. |
| [Changes](changes.md) | Plans, releases and what is checked before one goes out, rollouts in waves and taking one back, environments and promotion, packs, repair and offboarding. |
| [Signing in](signing-in.md) | The owner account, roles, the team, single sign-on and the audit log. |
| [Host API](host-api.md) | The API another system calls: customers, reports, embed tokens, exports, findings, and publishing a release from a pipeline. |
| [Webhooks](webhooks.md) | Being told when something happens, and checking that a delivery is genuine. |
| [Freshness](freshness.md) | How old each customer's data is, the promise you make about it, and how often it was kept. |
| [Usage](usage.md) | Which reports customers open and which nobody does, from Power BI's activity log and PBI-Ops's own embeds and exports. |
| [Subscriptions](subscriptions.md) | The email subscriptions people set up in Power BI on customers' reports, and which of them will not arrive. |
| [Alerts](alerts.md) | A Teams channel or people by email told when a refresh, import or plan fails, or a customer drifts. |
| [MCP server](mcp.md) | Connecting your own AI assistant: what it can read and write, and how applying a plan asks you first. |
| [Command line](cli.md) | The `pbi-ops` command, for people and pipelines, and the GitHub Action that publishes a report. |
| [Configuration](configuration.md) | Every setting the server reads. |
| [Operations](operations.md) | Running it for real: HTTPS, backups, upgrades, health, metrics, limits, logs. |
| [Kubernetes](kubernetes.md) | The Helm chart: database, sign-in to Power BI with a workload identity, ingress, metrics. |

PBI-Ops is an independent project and is not affiliated with Microsoft.
