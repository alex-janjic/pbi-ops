# Alerts

An alert tells a Teams channel, or a few people by email, when something goes wrong in the fleet. Anyone who is not a viewer adds alerts on the Alerts screen and chooses what each one hears about.

## What an alert can be told about

| Choice | A message is sent when |
|---|---|
| Failed refreshes | An import finds that a semantic model's refresh failed. |
| Data older than promised | An import finds that a customer's data is older than the [freshness](freshness.md) promised. |
| Customers that drift | An import finds that a customer lost something it should have: an expected item (standard, or from a pack it was given), its connection, its refresh schedule, its usual access or all its reports, or that an expected customer is not in Power BI. |
| Failed imports | An import fails, or part of one does, so what PBI-Ops shows is out of date. |
| Failed plans | A plan stops on a failed step, or pauses because a step in a wave failed. A plan stopped by a person is not an alert. |
| Plans waiting for a second person | A plan is written that someone other than its writer has to approve before it is applied. See [A second person](signing-in.md#a-second-person). |

Each thing is said once, when it is new. A refresh that keeps failing is not said again after every import; when it recovers and fails again later, it is.

One import or plan sends at most one message per choice, however much it found. A message lists up to ten things and then says how many more there are.

## A Teams channel

1. In Teams, open the channel, choose **Workflows**, and add **Post to a channel when a webhook request is received**.
2. Copy the address the workflow shows.
3. On the Alerts screen, choose **A Teams channel** and paste it.

The address is all anyone needs to post to the channel, so PBI-Ops stores it encrypted and never shows it again; the screen shows only the host it lives on. To give an alert a new address, change the alert.

Only the addresses Teams gives out are accepted: hosts under `logic.azure.com`, `powerplatform.com`, `powerautomate.com` or `webhook.office.com`. A message is an Adaptive Card with a title, the lines, and a button to the page in PBI-Ops that shows more.

## Email

Choose **People, by email** and give up to 20 addresses. Each person gets the message without seeing who else did. Email needs a mail server, set in the server's [configuration](configuration.md#email); until it is configured, the screen says that email alerts send nothing.

## Links back

A message links to the page that shows more, such as the Refresh screen, when the server knows the address people open it at. Set it with `PublicUrl`, for example `PublicUrl=https://fleet.example.com`. Without it, messages carry no link.

## When a message does not get through

It is tried again after 1 minute, 5 minutes, 30 minutes, 2 hours and 12 hours, and then given up. The Alerts screen shows the latest messages of each alert and why one failed. "Send a test" sends a message at once, to check that an alert arrives.

Messages are written to the database before they are sent, so none is lost if the server restarts in between, and a slow mail server never holds up an import.

For a system rather than a person, use a [webhook](webhooks.md): it carries every event as signed JSON.
