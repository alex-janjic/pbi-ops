# Usage

The Usage screen shows how often reports were opened in the last four weeks: which customers use their reports, and which standard reports nobody opens. A report nobody opens is still released, checked and kept in step for every customer, so it is worth asking whether to keep it.

## Where the numbers come from

| Source | What it counts |
|---|---|
| Power BI's activity log | Reports opened in Power BI, from the web, the apps or the mobile app. Read with each import. |
| PBI-Ops itself | Embed tokens it issued for the host product, and exports it started. Counted as it does them. |

A report counts as opened when someone opened it in Power BI, the host product asked for an embed token for it, or it was exported. A subscription that emails it is not someone opening it, and is not counted.

Only counts are kept: for each report and day, how often it was opened and by how many different people. Where your product embeds reports for its users under one service identity, every view is that identity's, so the count of people is one; the views still count. Who opened a report is used only to count people, while the day is read, and is never stored or shown.

## Reading the activity log

Each import reads the days of the activity log it has not read yet, one day at a time, oldest first, and keeps them. Microsoft keeps the log for 28 days, so:

- the first import reads the last four weeks;
- after that, each import reads only the days since the one before;
- if no import runs for longer than four weeks, the days in between are lost. Import at least weekly, for example with `pbi-ops import --wait` in a nightly job.

A day is read once it has ended in UTC and two more hours have passed, because events can take up to an hour to appear. Today is never read; what PBI-Ops itself hands out today is counted straight away.

The activity log covers the whole tenant. PBI-Ops asks only for reports being opened, one day at a time, and keeps the events of workspaces in scope; the rest are dropped while they are read. See [Security model](security.md#reading).

Microsoft hands the log out about an hour at a time, so one day takes about 25 requests, filtered or not. Microsoft allows 200 requests an hour for the whole tenant, and PBI-Ops keeps to 100 of them: about four days per import. So the first four weeks take about seven imports, at least an hour apart. What each import read is kept, the next goes on where it stopped, and the import says how many days are left. After that, a daily import reads one day, about 25 requests.

The identity needs to be a Fabric administrator, or a service principal allowed the read-only admin APIs: the same as for the import itself. See [Connecting Power BI](connecting.md).

## Switching it off

An owner can switch reading the activity log off on the System screen, under Connection. The next imports then leave the log alone. What was read before stays on the Usage screen, and only what PBI-Ops hands out itself is still counted.

## What it finds

Two findings come from usage. They are worth knowing and never affect a customer's health:

| Finding | When |
|---|---|
| Nothing opened in four weeks | A customer has reports, and none was opened in Power BI, in the host product or to export it. |
| Standard report nobody opens | No customer opened a standard report in four weeks, though customers have it. |

Neither is raised until nearly all of the four weeks have been read, so a first import does not call everything unused.

## In a customer's page

A customer's page shows the same four weeks for that customer, and each report in its list says how often it was opened, by up to how many people a day, and when last.
