# Subscriptions

The Subscriptions screen lists the email subscriptions people set up in Power BI on your customers' reports, and says which of them will not arrive. PBI-Ops only reads them. Each one is made, changed and sent by Power BI, as the person who owns it.

## What needs a look

| State | What it means |
|---|---|
| Sending | Switched on, not ending in the next 14 days, and its owner is still listed with access. |
| Owner lost access | The person who set it up is no longer listed by name with access to the workspace of the report it sends. Power BI sends a subscription as its owner, so it fails once they cannot open the report. |
| Ends soon | Its end date in Power BI is within 14 days. After that, Power BI sends it no more. |
| Ended | Its end date has passed, so nothing is sent. |
| Switched off | Someone switched it off in Power BI. |

Each state other than Sending is also a finding on the customer the report belongs to. "Owner lost access" weighs on the customer's health. Ended, ending and switched off are worth knowing and do not affect health: a subscription is often switched off or given an end date on purpose. Dismiss a finding that is as intended.

To fix one, open the report in Power BI from the row's link. Subscriptions are managed there, by their owner or a Power BI administrator.

## How they are read

Power BI keeps no list of every subscription in a tenant. It lists them per person. So each import asks for the subscriptions of:

- everyone listed by name with access to a workspace in scope;
- anyone it has already found owning a subscription here, so an owner who lost access is still read.

Of what comes back, only subscriptions on reports PBI-Ops imported are kept. A person's subscriptions elsewhere are dropped as they are read. Who receives a subscription is not read.

Someone who has access only through a group is not listed by name, so their subscriptions are not found. When such a person owns a subscription PBI-Ops already knows, it is shown as "Owner lost access". Dismiss that finding if the group still gives them access.

Each person takes at least one request. Microsoft allows 200 such requests an hour for the whole tenant, and PBI-Ops keeps to 100. With more people than that, an import reads 100 of them, says how many are left, and the next import reads those first. The screen says how many people have been read and when.

The identity needs to be a Fabric administrator, or a service principal allowed the read-only admin APIs: the same as for the import itself. See [Connecting Power BI](connecting.md).

## Reports sent by your own product

PBI-Ops does not send reports by email itself. A product that needs to send a customer's report in its own name can export it through the [host API](host-api.md) and send the file however it likes.
