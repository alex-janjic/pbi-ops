import type { Subscription } from "@pbi-ops/api-client"
import {
  Button,
  EmptyState,
  type FleetStatus,
  StatusBadge,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { useQuery } from "@tanstack/react-query"
import { createFileRoute } from "@tanstack/react-router"
import { CircleCheckIcon, ExternalLinkIcon, MailIcon } from "lucide-react"
import * as React from "react"
import { when } from "@/fleet/health"
import { CustomerLink, Figures, Screen, Sheet } from "@/fleet/screen"
import { subscriptionsQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/subscriptions")({
  head: () => ({ meta: [{ title: "Subscriptions · PBI-Ops" }] }),
  component: Subscriptions,
})

const STATE: Record<Subscription["state"], { status: FleetStatus; label: string }> = {
  Sending: { status: "healthy", label: "Sending" },
  OwnerWithoutAccess: { status: "warning", label: "Owner lost access" },
  Ending: { status: "action", label: "Ends soon" },
  Ended: { status: "skipped", label: "Ended" },
  Off: { status: "paused", label: "Switched off" },
}

/** Rows listed before "Show all" in the full list. */
const FIRST = 12

function day(value: string | null | undefined) {
  return value ? new Date(value).toLocaleDateString("en", { dateStyle: "medium" }) : null
}

/** What it sends, how often, and until when. */
function Sends({ subscription }: { subscription: Subscription }) {
  const how = [subscription.frequency, subscription.format ?? "a link"].filter(Boolean).join(", ")
  const until = day(subscription.endsAt)
  return (
    <div className="flex flex-col">
      <span className="text-ink">{how}</span>
      {until ? (
        <span className="type-caption text-ink-muted">
          {subscription.state === "Ended" ? "Ended" : "Until"} {until}
        </span>
      ) : null}
    </div>
  )
}

function Rows({ subscriptions }: { subscriptions: Subscription[] }) {
  return (
    <Sheet>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>Subscription</TableHead>
            <TableHead>Customer</TableHead>
            <TableHead>Set up by</TableHead>
            <TableHead>Sends</TableHead>
            <TableHead>State</TableHead>
            <TableHead>Power BI</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {subscriptions.map((subscription) => (
            <TableRow key={subscription.id}>
              <TableCell>
                <div className="flex flex-col">
                  <span className="font-medium text-ink">{subscription.title || subscription.report}</span>
                  {subscription.title && subscription.title !== subscription.report ? (
                    <span className="type-caption text-ink-muted">{subscription.report}</span>
                  ) : null}
                </div>
              </TableCell>
              <TableCell>
                <CustomerLink customer={subscription.customer} />
              </TableCell>
              <TableCell>
                <div className="flex flex-col">
                  <span className="text-ink">{subscription.owner}</span>
                  {subscription.ownerHasAccess ? null : (
                    <span className="type-caption text-attention-fg">Not listed on {subscription.workspace}</span>
                  )}
                </div>
              </TableCell>
              <TableCell>
                <Sends subscription={subscription} />
              </TableCell>
              <TableCell>
                <StatusBadge size="sm" {...STATE[subscription.state]} />
              </TableCell>
              <TableCell>
                <a
                  href={subscription.portalUrl}
                  target="_blank"
                  rel="noreferrer"
                  aria-label={`Open ${subscription.report} in Power BI, where its subscriptions are managed (new tab)`}
                  className="inline-flex items-center gap-1 whitespace-nowrap text-blue underline underline-offset-4 hover:text-blue-deep"
                >
                  Open
                  <ExternalLinkIcon aria-hidden className="size-3.5" />
                </a>
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </Sheet>
  )
}

function Subscriptions() {
  const view = useQuery(subscriptionsQuery)
  const [all, setAll] = React.useState(false)
  const data = view.data
  const look = data?.subscriptions.filter((x) => x.state !== "Sending") ?? []
  const count = (state: Subscription["state"]) => data?.subscriptions.filter((x) => x.state === state).length ?? 0
  const unread = data ? data.people - data.peopleRead : 0

  return (
    <Screen
      title="Subscriptions"
      lead="The email subscriptions people set up in Power BI on your customers' reports, read with every import. PBI-Ops only reads them: each is made, changed and sent by Power BI, as the person who owns it."
      state={view.isPending ? "loading" : view.isError ? "error" : "ready"}
    >
      {data && data.subscriptions.length === 0 ? (
        <EmptyState icon={MailIcon} title={data.peopleRead === 0 ? "No subscriptions read yet" : "No subscriptions on your customers' reports"} className="max-w-3xl">
          {data.peopleRead === 0
            ? "Subscriptions are read with every import, for each person listed by name with access to a workspace in scope. They show here after the next import."
            : `The subscriptions of ${data.peopleRead.toLocaleString("en")} ${data.peopleRead === 1 ? "person" : "people"} were read, and none sends one of your customers' reports.`}
        </EmptyState>
      ) : data ? (
        <>
          <p className="max-w-[66ch] type-ui text-ink-soft">
            Read for {data.peopleRead.toLocaleString("en")} of {data.people.toLocaleString("en")} {data.people === 1 ? "person" : "people"}, last on{" "}
            {when(data.lastReadAt)}.
            {unread > 0
              ? ` ${unread.toLocaleString("en")} ${unread === 1 ? "is" : "are"} still to be read; Power BI allows only so many requests an hour, so the next import reads them first.`
              : null}{" "}
            Someone with access only through a group is not seen.
          </p>

          <Figures
            figures={[
              { label: "Subscriptions", value: data.subscriptions.length },
              { label: "Owner lost access", value: count("OwnerWithoutAccess"), tone: "attention" },
              { label: `Ending within ${data.endingSoonDays} days`, value: count("Ending"), tone: "attention" },
              { label: "Ended", value: count("Ended") },
              { label: "Switched off", value: count("Off") },
            ]}
          />

          <section aria-labelledby="look" className="flex flex-col gap-3">
            <h2 id="look" className="type-subtitle">
              Subscriptions that need a look
            </h2>
            {look.length === 0 ? (
              <EmptyState icon={CircleCheckIcon} title="Every subscription is sending" className="max-w-3xl">
                None is switched off, ended or about to end, and every owner is still listed with access to what they send.
              </EmptyState>
            ) : (
              <Rows subscriptions={look} />
            )}
          </section>

          <section aria-labelledby="every" className="flex flex-col gap-3">
            <h2 id="every" className="type-subtitle">
              Every subscription
            </h2>
            <Rows subscriptions={all ? data.subscriptions : data.subscriptions.slice(0, FIRST)} />
            {!all && data.subscriptions.length > FIRST ? (
              <div>
                <Button variant="outline" size="sm" onClick={() => setAll(true)}>
                  Show all {data.subscriptions.length.toLocaleString("en")}
                </Button>
              </div>
            ) : null}
          </section>
        </>
      ) : null}
    </Screen>
  )
}
