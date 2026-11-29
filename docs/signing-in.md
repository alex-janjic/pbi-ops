# Signing in

## The owner

The first account is created in the setup, with the setup code from the server log. That account is an owner.

## Roles

| Role | Can |
|---|---|
| Owner | Everything, including the team, API keys, webhooks, single sign-on accounts and disconnecting. |
| Operator | Everything in day-to-day use: imports, rulings, plans, releases. |
| Viewer | Read every screen. Change nothing. |

That a viewer changes nothing is decided in one place in the server for every route, so a new feature is closed to viewers without anyone having to remember it.

There is always at least one owner: the last owner cannot be removed or given a lesser role.

## The team

An owner adds people on the Team screen with an email address, a role and a first password, and can change a role, set a new password or remove someone. A removal or a change of role takes effect at that person's next request, wherever they are signed in. Everyone can change their own password.

## A second person

An owner chooses, on the Team screen, which plans someone other than their writer has to approve before they are applied:

| Choice | Effect |
|---|---|
| No plan | Whoever may change things applies a plan alone. The default. |
| Plans that remove something | A plan with a step that deletes a workspace, a report or model, or a connection, or takes someone's access away, waits for a second person. |
| Every plan | Nothing is applied until a second person has approved it. |

A plan that waits says so on its page, and Apply stays locked. Any operator or owner other than its writer approves it there; a viewer cannot. A plan written by a pipeline with an API key is approved by a person. The approval is on the plan's page and in the audit log, and a plan that was approved keeps saying who approved it. Continuing a plan that paused or failed needs no new approval.

Approving changes nothing in Power BI. It only lets the plan be applied.

An [alert](alerts.md) can be told when a plan is written that waits for a second person.

## Single sign-on

PBI-Ops can sign people in through any OpenID Connect provider, for example Microsoft Entra ID, Okta, Keycloak or Auth0.

Register PBI-Ops with your provider as a web application using the authorization code flow, with this redirect address:

```
https://<your PBI-Ops address>/api/session/sso/callback
```

Then configure the server:

```yaml
environment:
  Auth__Oidc__Authority: "https://login.example.com/realms/main"
  Auth__Oidc__ClientId: "<client ID>"
  Auth__Oidc__ClientSecret: "<client secret>"
  Auth__Oidc__DisplayName: "Example Corp"       # shown on the button; optional
  Auth__Oidc__AutoProvision: "Viewer"           # optional; see below
```

The sign-in page then shows a button for it.

Who gets in:

- Someone whose email address is already on the Team screen signs in as that account, with its role.
- Someone who is not on the Team screen is refused, unless `Auth__Oidc__AutoProvision` is set to `Viewer` or `Operator`. Then an account with that role is created at their first sign-in.
- Nobody becomes an owner by signing in. That role is only given by an owner.

PBI-Ops keeps nothing of the provider's: no tokens, only who it was. An email address the provider says it has not verified is refused.

Behind a proxy that ends HTTPS, set `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` so the redirect address is built with `https`. See [Operations](operations.md).

## Sessions

A session is a cookie that cannot be read by scripts and is never sent on a request another site started. It lasts 12 hours from the last use. Sign-in attempts are limited per address (10 a minute unless configured otherwise).

## The audit log

Every request that changes something is recorded: who, what, when and how the server answered. That includes refused attempts, such as a viewer trying to change something. The Audit screen shows the log; it is open to every role.

API keys are in the log by their name.
