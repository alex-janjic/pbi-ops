# Changes

A change to the estate is a **plan**: a list of steps, each one small and safe to repeat. You read a plan before anything happens, and a plan that stops half-way is continued, not started over.

A plan is applied to a real Power BI tenant where the connection's owner allows changes; on a connection set to read-only it can be written and read, not applied. Applying one in a real tenant asks you to type what it changes: the workspace's name, or how many workspaces when there are several. See [What PBI-Ops may do](connecting.md#what-pbi-ops-may-do) and [Security model](security.md). In the demo fleet everything on this page works without any of that.

## Kinds of plan

| Plan | What it does |
|---|---|
| Onboard | Creates a customer's workspace on a capacity, gives the usual people access, creates its connections, publishes the standard reports and models from their newest releases, and points them at the connections. |
| Roll out | Publishes a release of a standard report or model to the customers you choose, in waves. |
| Repair | Written from the findings: starts refreshes that failed, switches refresh schedules back on. |
| Rebind | Points reports and models at the connection they should use. |
| Offboard | Removes a customer's access, connections, items and workspaces. Destructive steps are marked as such. |

## Writing a plan

A plan is written from the last import alone. Writing one sends nothing to Power BI.

For onboarding you give the customer's name. PBI-Ops works out the rest from how your existing customers are set up: the workspace name from your naming rule, the access your workspaces usually have, the connections your customers usually have, and the standard catalog. Where a connection points is inferred from the existing ones; the parts that differ from customer to customer are shown as blanks, like `<database>`, for you to fill in.

Two things can be left out. **Connections**: the plan then creates none, and reports are published without being pointed at one, so those that read a database show no data yet. **Access**: untick any of the usual grants, or all of them; whoever applies the plan can open the new workspace either way.

Someone can also be added by name: a user by the email address they sign in with, a group or an application by its object ID, each with a role. They are given that role on every workspace the plan creates.

### The first customer

A first customer has no fleet to be set up like, so the plan is made from what you state:

- the workspace name comes from the naming rule you wrote in setup;
- the reports are the ones you added to the catalog and marked standard;
- access is whoever you name. If you name nobody, only the identity PBI-Ops connects with can open the workspace, and the plan says so;
- **connections are made only if you wrote down how.** There is no customer yet to learn it from. See [How connections are made](#how-connections-are-made). Without that the plan creates none and says so, and reports that read a database show no data.

See [Starting from an empty Power BI](getting-started.md#starting-from-an-empty-power-bi).

The plan page lists every step in words. Read it. Nothing happens until it is applied.

## Checking rights first

PBI-Ops changes Power BI with the rights of the identity it signs in as, and has none of its own. On a real tenant the plan page has **Check rights**: it works out which rights the steps still to do need and says, for each, whether the identity has it.

| It says | When |
|---|---|
| In place | Power BI said so: the identity may assign to the capacity, administers the gateway, or is listed on the workspace with a role that is enough. |
| Missing | Power BI said otherwise. The step that needs this right would fail. |
| Cannot tell | It cannot be read from outside. This is not a polite word for missing. |

What it looks at:

- **Capacities.** A new workspace is put on a capacity, which needs admin rights or assign permissions on it. Power BI reports that right, so this is either in place or missing.
- **Creating workspaces.** Whether the identity may create a workspace at all is a tenant setting. It always says "cannot tell", and names the setting.
- **Workspaces that exist already.** The identity is looked for among those the last import found on the workspace. Listed with enough of a role, it is in place: Contributor or more to publish, delete or refresh content, Admin to delete the workspace or to change who has access. A Member can change access up to its own role, so for a Member that says "cannot tell". Not listed itself, it says "cannot tell": the identity may have the role through a group, and PBI-Ops does not read who is in a group. Pointing an item at a connection and switching a refresh schedule on take the item over first; PBI-Ops is sure that works for an Admin and says "cannot tell" for a Member or Contributor. A workspace the plan itself creates is not asked about: whoever creates a workspace is its admin.
- **Gateways.** Creating, deleting and using connections needs admin permissions on the gateway. Power BI hands a gateway over only to an admin of it, so PBI-Ops asks for it and reads the answer.

The check only reads: the capacities, and each gateway the plan uses. Every request is on the API receipt. It stores nothing and never blocks: a plan can be applied whatever the check says, and a step that lacks a right fails with what Power BI answers, after which the plan can be continued. Workspaces with the same answer are one line, however many there are. The same check is `POST /api/plans/{id}/rights`.

## Applying a plan

Applying asks for what the plan cannot hold: a credential for each connection it creates. A credential is used for that run only and is not stored.

Where a plan is carried out in a real estate, applying also asks you to type the name of the workspace it changes.

Steps run in order. Each one records what it did. If a step fails, the plan stops there and says why; "Continue" runs that step again and carries on. Because every step means "make sure this is so", running one twice does no harm.

A running plan can be stopped. It finishes the step it is on and then stops.

An owner can require a second person for plans that remove something, or for every plan. Such a plan waits until someone other than its writer approves it on its page. See [A second person](signing-in.md#a-second-person).

## Releases and rollouts

A **release** is a version of a standard report or model: a `.rdl` or `.pbix` file you upload in the catalog with a version name. PBI-Ops keeps the file and reads what it can from it, for example a paginated report's parameters.

A **rollout** publishes a release to the customers that have the report, to every customer, or to one customer you name. For a report in a [pack](#packs) there is a fourth choice: the customers given that pack. It runs in **waves**: a small first wave, then a stop for you to look at the result, then the rest. If the first wave shows a problem, you stop there and the remaining customers are untouched.

### What changed in a release, and what is checked

Every release has a page of its own, opened from the report's releases. It shows three things, all read from the uploaded file and the last import. Power BI is not asked and nothing is rendered.

**What is in it.** For a paginated report: its parameters and whether each needs a value, its data sources and datasets, and the subreports it uses. For a Power BI report: its pages, and whether the file carries its semantic model. Where a data source points and what a dataset asks are never shown, because either can hold something secret.

**What changed** since the release uploaded before it, or since any other you pick. Releases are compared by what their files declare. A parameter that is new, gone or of another type, a new data source, a dataset whose query or fields changed, a subreport that is now needed: each is a line. Changes that something outside the report has to follow are marked. How the report looks is not compared, so a moved column or a new colour does not show.

**What was checked** before it goes out:

| Check | What it looks at |
|---|---|
| Whoever sends parameters | Whether a system that exports the report through the host API, sending what the release before took, has to change. |
| Subreports | Whether each customer that would get the release has the subreports it uses. |
| Connections | Whether, for each of those customers, the connection to point it at is known. |
| Data sources | Whether it has more than one. A plan points a report at one connection. |
| The file | Whether it is the same file as another release. |
| Where it has been | With several environments: whether a plan has published the release in the environment before the one it is going to. |

A check says "Fits", "Read this" or "Will not work". None of them blocks a rollout: the rollout form repeats what was found, and the plan carries it under "Know before applying". A check that passes says the pieces fit. It does not say the report shows the right numbers; for that, let the first wave go out, look at it, and then continue.

### Taking a rollout back

A rollout that is over, because it succeeded or was cancelled, can be rolled back from its page. The rollback is a plan like any other: you read it before anything happens.

PBI-Ops keeps no copy of what a rollout overwrites. Going back therefore means publishing an earlier release again:

- Where an earlier plan had published a release to the customer, that release is published again.
- Where what was there before came from somewhere else (published by hand, or by another tool), there is no file to put back. Those customers are left as they are and the plan names them. You can name a release to publish there instead.
- Where the rollout gave a customer the report for the first time, the report stays. Removing it has to be asked for, and the plan then lists each removal.
- Where a later plan has published another release since, the customer is left alone.

A rollout that is paused or failed could still go on, so it has to be cancelled before it can be rolled back.

PBI-Ops knows which release is where from its own plans only. A report someone changed in Power BI after a rollout still counts as that release here.

### A report no customer has yet

The catalog is worked out from what your customers have, so a new report is not in it. To add one, choose **Add a report** on the Catalog screen and pick its file. The file becomes the first release of a new item, named after the file unless you type another name. Adding it publishes nothing.

The new item says that no customer has it yet. Uploading it does not make it standard, so it is not published when a customer is onboarded. From its page you roll a release out to one customer to try it, or to every customer. There is nothing to update, so "customers that have it" is not offered.

To make it standard, tick **Make it standard** when you add it, or switch it on in the catalog list afterwards. Every customer you onboard from then on is given it, and the customers you already have are shown as lacking it until a rollout gives it to them. While the fleet has no customer at all, **Make it standard** starts ticked: that is how the standard set is declared before there is anything to work it out from.

After the next import that finds it at a customer, it is an item like any other. Without a ruling it counts as standard once at least half of your customers have it. If you delete its last release before any customer has it, it leaves the catalog.

## Making a customer's report standard

A customer sometimes builds a report of its own that every customer should have. On the customer's page, a report that is neither standard nor part of a pack has **Make standard**. It opens a page that says what the report becomes:

- **A new item in the catalog**, or, when the catalog has an item of that name already, its next release. The name can be changed there.
- **Standard**: every customer is expected to have it, so all of them lack it until a rollout reaches them.

What happens to the report's file depends on its kind:

| Kind | The file |
|---|---|
| Paginated report | PBI-Ops fetches its definition (.rdl) from Power BI. A definition holds no data: only the layout and what the report asks its data source. Another file can be uploaded instead. |
| Power BI report | PBI-Ops does not fetch it. A .pbix usually carries its semantic model with the customer's data in it, and publishing that to every customer would hand one customer's data to all of them. Upload a copy without the data. |

Fetching the definition needs the signed-in identity to have access to the customer's workspace. When Power BI refuses, the page says so; upload the file instead.

Nothing is published. The release says which customer's report it was made from, and **Roll it out** opens the rollout for it, as for any release. The customer's own copy stays as it is until someone removes it.

## Environments and promotion

The naming rule can say which environment a workspace is in: `ACME-UAT-Contoso` is Contoso in UAT, `ACME-PROD-Contoso` is Contoso in production. A customer is one customer however many environments it is in, with a workspace in each.

Where the rule names more than one environment, everything that changes or judges a workspace does so one environment at a time:

- **A rollout goes to one environment.** The rollout form asks where it goes, and the plan says so in its title. Customers that are not in that environment are not part of it.
- **Each environment reads through its own connections.** A report published in UAT is pointed at the customer's UAT connection, never at its production one. A connection belongs to the environment whose workspace it is named after, or whose models read through it.
- **What a customer should have, it should have in each environment.** A standard report that is in production and not in UAT is missing in UAT: the finding says where, and a repair publishes it there.
- **Onboarding a customer that exists already** sets it up in a further environment. The plan says that it is the same customer.

The **order** of the environments is the path a release takes, first to last. PBI-Ops reads it off the names (development, then test, then UAT or staging, then production) and you can state it yourself on the Changes screen.

**Promotion** is a rollout of the same release to the next environment. A release's page shows how far it has got: in each environment, how many customers a plan last gave it. Once it is out somewhere, "Promote to …" opens the rollout for the environment that comes next. Going to an environment while the one before it has not had the release is possible, and the checks say so first.

Which release is where is known from PBI-Ops's own plans only. A report someone published by hand is not counted.

With one environment, or none named in the rule, none of this shows: a rollout goes to every customer's workspace, as before.

## Packs

The standard set is what every customer should have. A **pack** is a named set of reports and models that only some customers get: an add-on, a module, a tier. A customer **given** a pack is expected to have what is in it, on top of the standard set. Making a pack, changing it, or giving it to a customer changes nothing in Power BI.

You make packs on the Catalog screen. PBI-Ops also looks at what your customers already have and offers what looks like a pack: two or more reports, not standard, that mostly the same customers hold. Naming one makes it a pack and gives it to the customers that have at least half of it. A report and the semantic model behind it count as one thing, so a single report is never offered.

What a pack changes:

- **What is standard.** An item in a pack is for the customers given the pack, so it is no longer taken as standard just because most customers have it. If you rule it standard in the catalog, the ruling counts and every customer is expected to have it.
- **What is missing.** A customer given a pack that lacks one of its items has a finding, "Expected items missing", which names the item and the pack. A repair publishes it, like any missing standard report. A report needs an uploaded release for that; the pack's page says which have none.
- **What is there without the pack.** A customer that has an item from a pack it was not given has a finding, "Items from a pack it was not given". It weighs nothing on the customer's health. Give the customer the pack, or dismiss the finding if the report is there on purpose. A repair never removes anything, so it does not act on this.
- **Onboarding.** The onboarding form lists the packs. The ones you tick have their reports published with the standard ones, and the customer is recorded as having them when the plan is applied. Writing the plan alone gives nobody anything.
- **Rollouts.** A release of a pack's report can go to the customers given the pack: an update for those that have it, the report for those that lack it. Sending it to every customer is still possible, and the plan then says how many get it without having the pack.

**Packs from your own product.** If the product that sells the reports knows which customer bought which pack, it can say so through the [host API](host-api.md#packs), one customer at a time or for all of them with the list of expected customers. That works for a customer that is not in Power BI yet: when it is onboarded, the plan includes the packs it was given without being asked, and says so.

A pack is given to a customer by the customer's name, so it stays given when the naming rule is confirmed again. Removing a pack removes the record of who had it and nothing else: its reports stay in the catalog and with every customer that has them.

## How connections are made

A plan that onboards a customer, or repairs one that lacks a connection, makes connections one of two ways:

- **Learned.** Where most customers have a connection named after their workspace with the same ending, PBI-Ops takes that as how they are made: the type, the gateway, and the shape of where it points.
- **Written down.** On the Connections screen you say it yourself: how the name ends (the connection is named after the customer's workspace, for example `ACME-PROD-Contoso-Warehouse`), the type (PostgreSQL, SQL Server, MySQL or ODBC), the gateway, where it points, and the privacy level. In where it points, `{customer}`, `{customer:lower}` and `{customer:upper}` stand for the customer's name. Where both speak of the same ending, what you wrote down counts.

A connection can only be made on a **gateway in scope**. A gateway is in scope when a semantic model in scope reads through it. An owner can put another in scope on the Connections screen, which is how a new estate gets its first. Of what is on a gateway chosen that way, PBI-Ops stores only the connections named after a workspace in scope; a gateway is often shared, and the rest is not this fleet's.

Power BI lets connections be created from outside on on-premises gateways only, and the identity PBI-Ops signs in as must be an admin of the gateway. A password is never part of what is written down: the credential is asked for when the plan is applied.

## Which connection a report reads through

PBI-Ops infers which of a customer's connections each kind of item uses from how your existing customers are set up. Where you wrote down one way of making connections and there is no other, everything reads through that one. On the Connections screen you can rule on it instead, per type of connection. Plans follow the ruling.

## After a plan

A plan that changed the estate starts an import when it finishes, so the screens show the result. If you use [webhooks](webhooks.md), `plan.finished` says how it ended.
