# Freshness

Freshness answers the question a customer asks: how old is the data I am looking at? It is one number per customer, measured against a promise you set, with a record of how often the promise was kept.

## A customer's data age

A customer's data is as old as the last successful refresh of each of its semantic models. If nine models refreshed last night and one last week, part of its data is a week old: the reports on that one model show week-old numbers.

- **Models that read live** (DirectQuery, live connections, paginated reports on a gateway) have no refresh on record and do not count. A customer with nothing else has no data age; it is shown as reading live.
- **Only the environment its users work in counts:** the one furthest along the way releases are promoted, usually production. A UAT copy that is left to go stale breaks no promise. See [Environments](changes.md#environments-and-promotion).
- **A failed refresh does not reset the age.** Power BI reports only a model's last refresh. When that failed, PBI-Ops uses the last success an earlier import saw. A model that failed before PBI-Ops ever saw it succeed makes the age not known yet, unless another model is already older than promised.

The age is worked out from what the last import read, and it grows between imports, as the data does.

## The promise

On the Refresh screen an owner sets how old a customer's data may be, from 1 hour to 30 days. It is 24 hours until someone changes it.

A customer whose data is older than that is a finding, *Data older than promised*. It weighs on the customer's health as a warning, names the model that holds it back, and can be sent as an [alert](alerts.md). A failed refresh is a finding of its own as well; this one also catches a schedule that was switched off, or one that runs less often than promised.

## A promise for one model

A model that refreshes once a month cannot keep a promise of a day, and one whose data never changes has no age that matters. On the Refresh screen, under *What each model is held to*, an owner can give a model its own promise, or leave it out. It applies to the model by its name, for every customer that has it. The table also says how many customers have each model and how old its data typically is, which is the place to start.

A customer is then on time when every one of its models is within its own promise. The model the screens name is the one furthest behind its promise: a monthly model twenty days into a month does not hide a daily model that stopped yesterday, and the finding says which promise was broken, for example "Monthly-Summary is 43 days old, older than the 35 days promised for it."

## Kept or not

Each import notes how old every customer's models are. The Refresh screen counts, over the last 30 days, how many of those looks found the data within the promise: for the fleet, and for each customer. That share is the number to promise from, for example "fresh within 24 hours 99% of the time".

- Ages are noted, not verdicts, so changing the promise, or a model's own, re-reads the whole record at once.
- The record is only as good as how often you import. Import at least daily, for example with `pbi-ops import --wait` in a nightly job, and at a time that is not always right after the refreshes.
- A look whose age was not known is left out. Notes older than 90 days are let go.

## For the host product

The host API's customers carry `freshness` (`Fresh`, `Stale`, `Unknown` or `NotApplicable`) and `dataAsOf`, the time to show as "data as of" in your product. See [Host API](host-api.md).
