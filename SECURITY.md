## Reporting a vulnerability

Use GitHub's private reporting: open the repository's **Security** tab and choose **Report a vulnerability**, or go to <https://github.com/alex-janjic/pbi-ops/security/advisories/new>.

Please do not open a public issue, discussion or pull request for a vulnerability until a fix is released.

A useful report says which version you run, what you did, what happened, and what you expected. A request, a log line or a short script that shows it is the best help.

## What to expect

- An answer within a week saying whether it is confirmed.
- A fix in a new release, with a GitHub security advisory describing it. You are credited in the advisory unless you would rather not be.
- If it is not a vulnerability, an explanation, and an ordinary issue if it is still a bug.

## Supported versions

Fixes go into the latest release. Upgrade to it to get them.

| Version | Supported |
|---|---|
| 1.x (latest) | Yes |
| Earlier | No |

## In scope

- PBI-Ops sending something to Microsoft that is not on its route lists, or changing anything without a person applying a plan.
- A change reaching outside the capacities, workspaces or gateways it was given.
- A key, operator or tenant reading or changing what belongs to another tenant.
- Credentials, tokens or keys appearing in logs, exports, the audit log, API answers or the MCP server.
- Getting past sign-in, roles, the second-person rule or the confirmation asked before a plan is applied.

## Out of scope

- Problems in Power BI, Microsoft Entra ID or the on-premises data gateway themselves. Report those to Microsoft.
- A deployment that ignores the guidance in the [security model](docs/security.md), for example one served without TLS.
- Findings from automated scanners without a way to exploit them.

How PBI-Ops keeps reading and changing apart, and what it may touch, is described in the [security model](docs/security.md).
