# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

Confirmed by the project owner on 2026-11-20:

- Workspace with a shared UI package: `packages/ui` holds design tokens, the Tailwind v4 theme, shadcn components and motion primitives.
- `apps/web` is the admin UI: Vite + React + TypeScript single-page app with TanStack Router and Query. It consumes `packages/ui`. The living styleguide is its `/styleguide` route.
- `apps/site` is the landing page: Vite + React + TypeScript. It consumes the same package.
- Styling is Tailwind CSS with shadcn/ui components.
- `apps/server` is the backend: .NET 10 (LTS), ASP.NET Core, PostgreSQL. One process serves the REST API, background work and the built admin UI. The web UI is a view onto API-managed state and never calls Microsoft APIs directly.
- `packages/api-client` is the typed client the admin UI uses, generated from the server's OpenAPI document.

Package manager: npm workspaces, chosen during setup because pnpm was not installed on the owner's machine. Open to change.

## Users

Primary audience: SaaS providers and internal platform teams that operate Power BI for many customers, typically one workspace per customer and hundreds of customers.

| Persona | Job |
|---|---|
| SaaS platform owner | Keep hundreds of customer environments running: fleet health, releases, capacity, drift |
| Reporting engineer | Publish a standard report once and ship it to customers: packages, validation, preview, deployments |
| Support or operations engineer | Diagnose one customer's broken report or refresh: customer detail, error timeline, retry, audit |
| DevOps engineer | Manage reports through source control and automation: CLI, GitHub Actions, API, configuration files |
| Security administrator | Keep access scoped and review every change: identity settings, RBAC, approval logs |

## Product Purpose

PBI-Ops is the open-source control plane for Power BI at scale: one place to create, import, deploy, update, monitor and retire hundreds or thousands of customer Power BI environments.

Managing Power BI for 500 customers is an operations problem, not a report-authoring problem. Power BI exposes APIs for individual operations; PBI-Ops connects them into a reliable end-to-end lifecycle.

Success means an operator can identify failed customers and their errors without reading backend logs, every deployment is traceable to a release, customer, caller and provider response, and every failed operation can be retried or is clearly marked as requiring human intervention.

## Positioning

- Fleet first: every feature works for 1 or 500 customers.
- Self-hosted first: bring your own Microsoft tenant, capacities, identities and reporting assets.
- Open source under Apache-2.0. Website: https://pbiops.app.
- Read first, write second: discovery and dry-run work before any change is allowed; existing workspaces are adopted without being deleted or recreated.
- Controlled rollouts: waves, approvals, retries, stop rules and an audit trail, rather than one-shot bulk scripts.

## Operating Context

Core journeys:

1. New customer: create customer, select identity, create workspace, assign capacity, deploy standard package, bind customer data, validate refresh, activate.
2. Existing customer: connect Microsoft tenant, discover workspace, match customer, import metadata read-only, review differences, adopt.
3. Report upgrade: commit template, build release, validate, deploy to canary customers, review health, continue to the rest of the fleet, report exceptions.
4. Broken refresh: detect failure, show source error and last good run, assign incident, retry safely or mark as requiring human action.
5. Offboarding: review resources, export inventory, disable automation, require confirmation, retain or delete according to policy.

Planned admin surfaces: onboarding wizard, fleet overview (search and filters over 500+ customers), customer details, report catalog and release pages, rollout center, drift and repair screen, audit explorer.

Operators also work through a CLI, GitHub Actions and the REST API; the web UI offers the same workflows.

## Capabilities and Constraints

Terminology (use these words exactly; "tenant" is avoided because Microsoft's meaning is ambiguous):

- Installation, Microsoft connection, Customer, Workspace, Report package, Release, Deployment, Fleet rollout, Observed state, Desired state, Drift.

States the interface must express:

- Deployment and rollout: running, succeeded, failed, skipped, blocked, requiring action; rollouts can be paused, resumed and cancelled.
- Health: healthy, warning, unhealthy, unknown, each with a reason code. Stale telemetry is never shown as healthy.
- Customer: active, paused, retired.
- Onboarding steps: IdentityReady, WorkspaceReady, CapacityAssigned, PackageDeployed, Configured, Verified, Active.
- Drift findings carry a severity and a recommended action; repair previews carry risk labels.

Constraints:

- Destructive operations require explicit confirmation or policy approval. No surprise changes.
- Roles: Owner, Operator, Viewer. Read-only users cannot approve changes.
- Unsupported operations (identity type, licensing, API capability) are shown as unsupported with an explanation rather than failing silently.
- The UI must distinguish measured metrics from unavailable ones.
- Every external resource links to its Microsoft portal page.
- Fleet overview search and filters must work with at least 500 customers.

Undecided: project status is "Proposed", version 0.1. No frontend code existed before the design system setup. The landing page's call to action and its content are not yet defined.

## Brand Commitments

- Name: PBI-Ops. Tagline: "The open-source control plane for Power BI at scale."
- One-sentence description: "Provision, deploy, monitor and maintain Power BI reports and workspaces across hundreds of customers from one place."
- PBI-Ops is independent and not affiliated with Microsoft; branding must pass a basic trademark review (FLEET-130). The palette may evoke the Microsoft / Power BI / Fabric family but must not reuse Microsoft logos or marks.
- Visual reference made binding by the owner: gaiia.com. The product and the landing page follow its design and its animations, with colours oriented toward Microsoft / Power BI / Fabric instead of gaiia's.
- Colour choices for the product and the landing page are to be grounded in colour psychology.
- The product should be very user friendly and intuitive, and operators should have fun using it.
- One design system covers the admin UI, the landing page and everything built later.

## Evidence on Hand

- The project plan (source of this file), including the backlog, data model, API shape and acceptance scenarios.
- Planned public demo: 500 simulated customer workspaces, one versioned report package, one controlled fleet rollout and a health dashboard showing failures and retries.

Absent, and not to be fabricated: customers, testimonials, logos of adopters, benchmarks, pricing, performance claims, screenshots of a shipped product.

## Product Principles

1. Fleet first. A screen that only works for one customer is unfinished.
2. Read first, write second. Show the preview, the diff and the target set before anything changes.
3. No surprise changes. Destructive or irreversible actions are explicit, confirmed and audited.
4. Honest state. Unknown, stale and unsupported are first-class states, never dressed as healthy.
5. Useful without AI. Core operations are deterministic and explainable.

## Accessibility & Inclusion

Target assumed by the design system (not yet confirmed by the owner): WCAG 2.2 AA. State is never conveyed by colour alone; every status pairs colour with an icon and a label. Motion respects `prefers-reduced-motion`.
