import type { Plan, PlanStatus, PlanStep } from "@pbi-ops/api-client"
import {
  Badge,
  Button,
  Checkbox,
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
  EmptyState,
  Input,
  Progress,
  Skeleton,
  StatusBadge,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
  type Wave,
  WaveTrack,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, Link, useNavigate, useRouteContext } from "@tanstack/react-router"
import { ArrowLeftIcon, LockIcon, SearchXIcon, ServerOffIcon } from "lucide-react"
import * as React from "react"
import { Field } from "@/auth/field"
import { FormError } from "@/auth/form-error"
import { PasswordField } from "@/auth/password-field"
import { LimitNotice, LockNotice, PLAN_KIND, PLAN_STATUS, RefusalNotice, STEP_STATUS } from "@/fleet/changes"
import { when } from "@/fleet/health"
import { RightsList } from "@/fleet/rights"
import { Rollback } from "@/fleet/rollback"
import { CellText, CustomerLink, Figures, Sheet } from "@/fleet/screen"
import { applyPlan, approvePlan, cancelPlan, checkPlanRights, continuePlan, deletePlan, fleetChanged, planQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/changes/$planId")({
  head: () => ({ meta: [{ title: "Plan · PBI-Ops" }] }),
  component: PlanPage,
})

/** Rows drawn before the operator asks for the rest. A rollout across a fleet has thousands of steps. */
const PAGE = 200

/**
 * A rollout as its waves, counted in customers: a customer is done when all of its steps are settled,
 * and counts as failed when any of them failed or was skipped.
 */
function wavesOf(steps: PlanStep[], status: PlanStatus): Wave[] {
  const byWave = new Map<number, Map<string, PlanStep[]>>()
  for (const step of steps) {
    const customers = byWave.get(step.wave) ?? new Map<string, PlanStep[]>()
    const who = step.customer?.id ?? step.customerName ?? ""
    customers.set(who, [...(customers.get(who) ?? []), step])
    byWave.set(step.wave, customers)
  }

  let gated = false
  return [...byWave.entries()]
    .sort(([a], [b]) => a - b)
    .map(([wave, customers]) => {
      const all = [...customers.values()]
      const settled = all.filter((x) => x.every((s) => s.status === "Done" || s.status === "Failed" || s.status === "Skipped"))
      const failed = all.filter((x) => x.some((s) => s.status === "Failed" || s.status === "Skipped")).length
      const started = all.some((x) => x.some((s) => s.status !== "Pending"))
      const finished = settled.length === all.length

      let state: Wave["state"] = "pending"
      if (failed > 0 && status !== "Running") state = "stopped"
      else if (finished) state = "done"
      else if (started && status === "Running") state = "running"
      else if (status === "Paused" && !gated) {
        // The first wave that has not gone out is the one waiting for a person.
        state = "gate"
        gated = true
      }

      return { label: wave === 1 ? "First" : "Wave", size: all.length, done: settled.length, failed, state }
    })
}

function Frame({ children }: { children: React.ReactNode }) {
  return (
    <div className="flex flex-col gap-8 px-5 py-7 sm:px-8 sm:py-10 lg:px-12">
      <Link to="/changes" className="inline-flex items-center gap-1.5 self-start type-ui text-ink-soft hover:text-ink">
        <ArrowLeftIcon aria-hidden className="size-4" />
        Changes
      </Link>
      {children}
    </div>
  )
}

/** Stands for every connection, where one credential is used for all of them. */
const ALL = "*"

/**
 * Applying changes a customer's Power BI. It is asked for once more, with what it will do spelled out.
 * Where the plan is carried out in a real estate, the workspace has to be named before it goes.
 */
function GoButton({ plan, verb, onError }: { plan: Plan; verb: "apply" | "continue"; onError: (message: string | null) => void }) {
  const [open, setOpen] = React.useState(false)
  const [typed, setTyped] = React.useState("")
  const asked = plan.confirmationText ?? null

  // A real gateway wants a credential for each connection the plan still makes. It lives in this dialog and nowhere else.
  const needs = plan.credentialsFor ?? []
  const [same, setSame] = React.useState(true)
  const [secrets, setSecrets] = React.useState<Record<string, { username: string; password: string }>>({})
  const shared = same || needs.length === 1
  const secretFor = (name: string) => secrets[shared ? ALL : name] ?? { username: "", password: "" }
  const supplied = needs.every((name) => secretFor(name).username.trim() !== "" && secretFor(name).password !== "")
  const forget = () => {
    setTyped("")
    setSecrets({})
  }

  const go = useMutation({
    mutationFn: () => {
      const credentials = needs.map((name) => ({ connectionName: name, username: secretFor(name).username.trim(), password: secretFor(name).password }))
      const confirm = asked ? typed.trim() : null
      return verb === "apply" ? applyPlan(plan.plan.id, confirm, credentials) : continuePlan(plan.plan.id, confirm, credentials)
    },
    onMutate: () => onError(null),
    onError: (error) => onError(error.message),
    onSettled: () => {
      setOpen(false)
      forget()
    },
  })
  const steps = plan.plan.steps - plan.plan.done
  const removes = plan.destructive
  const label = verb === "apply" ? "Apply plan" : plan.plan.status === "Paused" ? "Continue" : "Try again from here"

  if (verb === "apply" && plan.approval?.waiting) {
    return (
      <Button disabled aria-describedby="approval">
        <LockIcon aria-hidden />
        Apply plan
      </Button>
    )
  }

  if (verb === "apply" && (plan.locked || plan.refusal)) {
    return (
      <Button disabled aria-describedby="lock">
        <LockIcon aria-hidden />
        Apply plan
      </Button>
    )
  }

  // Going on with a plan in the demo fleet needs no second question: it was asked when the plan was applied.
  if (verb === "continue" && !asked && needs.length === 0) {
    return (
      <Button disabled={go.isPending} onClick={() => go.mutate()}>
        {label}
      </Button>
    )
  }

  const named = (!asked || typed.trim() === asked) && supplied
  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        setOpen(next)
        if (!next) forget()
      }}
    >
      <DialogTrigger asChild>
        <Button variant={removes > 0 ? "destructive" : "default"}>{label}</Button>
      </DialogTrigger>
      <DialogContent className="max-h-[calc(100dvh-2rem)] overflow-y-auto">
        <form
          className="contents"
          onSubmit={(event) => {
            event.preventDefault()
            if (named && !go.isPending) go.mutate()
          }}
        >
          <DialogHeader>
            <DialogTitle>
              {verb === "apply" ? "Apply" : "Go on with"} “{plan.plan.title}”?
            </DialogTitle>
            <DialogDescription>
              {steps === 1 ? "Its 1 step is" : `Its ${steps.toLocaleString("en")} steps are`} carried out in order, starting now.{" "}
              {removes > 0
                ? `${removes === 1 ? "1 of them removes" : `${removes.toLocaleString("en")} of them remove`} something, and that cannot be undone from here.`
                : "None of them removes anything."}
              {asked ? " This is carried out in Power BI itself, not in a demo." : ""}
            </DialogDescription>
          </DialogHeader>
          {asked ? (
            <div className="flex flex-col gap-1.5">
              <label htmlFor="confirm-change" className="type-ui font-medium text-ink">
                Type <span className="type-data break-all">{asked}</span> to go on
              </label>
              <Input
                id="confirm-change"
                value={typed}
                autoComplete="off"
                spellCheck={false}
                className="type-data"
                onChange={(event) => setTyped(event.target.value)}
              />
            </div>
          ) : null}
          {needs.length > 0 ? (
            <fieldset className="flex flex-col gap-3">
              <legend className="type-ui font-medium text-ink">
                {needs.length === 1 ? (
                  <>
                    Credential for <span className="type-data break-all">{needs[0]}</span>
                  </>
                ) : (
                  `Credentials for the ${needs.length.toLocaleString("en")} connections this plan creates`
                )}
              </legend>
              <p className="pt-1.5 type-caption text-ink-muted">
                The database user a new connection signs in with. It is encrypted for the gateway before it leaves,
                used for this run and never stored.
              </p>
              {needs.length > 1 ? (
                <label htmlFor="same-credential" className="flex cursor-pointer items-center gap-3">
                  <Checkbox id="same-credential" checked={same} onCheckedChange={(on) => setSame(on === true)} />
                  <span className="type-ui text-ink">Use the same for all of them</span>
                </label>
              ) : null}
              {(shared ? [ALL] : needs).map((key) => {
                const suffix = key === ALL ? "" : ` for ${key}`
                const value = secrets[key] ?? { username: "", password: "" }
                const set = (part: "username" | "password") => (event: React.ChangeEvent<HTMLInputElement>) =>
                  setSecrets((previous) => ({ ...previous, [key]: { ...value, [part]: event.target.value } }))
                return (
                  <div key={key} className="flex flex-col gap-3">
                    {key === ALL ? null : <p className="type-data break-all text-ink">{key}</p>}
                    <Field label={`User name${suffix}`} value={value.username} onChange={set("username")} autoComplete="off" spellCheck={false} />
                    <PasswordField label={`Password${suffix}`} value={value.password} onChange={set("password")} autoComplete="off" />
                  </div>
                )
              })}
            </fieldset>
          ) : null}
          <DialogFooter>
            <DialogClose asChild>
              <Button type="button" variant="outline">
                Not now
              </Button>
            </DialogClose>
            <Button type="submit" variant={removes > 0 ? "destructive" : "default"} disabled={go.isPending || !named}>
              {removes > 0 ? "Apply and remove" : verb === "apply" ? "Apply" : "Go on"}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

/** Who has to approve a plan before it is applied, and whether someone has. */
function Approval({ plan, onError }: { plan: Plan; onError: (message: string | null) => void }) {
  const { operator } = useRouteContext({ from: "/_app" })
  const approval = plan.approval
  const approve = useMutation({
    mutationFn: () => approvePlan(plan.plan.id),
    onMutate: () => onError(null),
    onError: (error: Error) => onError(error.message),
  })
  if (!approval) return null

  if (!approval.waiting) {
    return approval.approvedBy ? (
      <p className="type-caption text-ink-muted">
        Approved by {approval.approvedBy} {when(approval.approvedAt)}
      </p>
    ) : null
  }

  const writer = operator.email.toLowerCase() === plan.plan.createdBy.toLowerCase()
  return (
    <section
      aria-labelledby="approval"
      className="flex max-w-3xl flex-col gap-3 rounded-md border border-attention-line bg-attention-bg p-4"
    >
      <div className="flex flex-col gap-1">
        <h2 id="approval" className="type-ui font-semibold text-ink">
          Waiting for a second person
        </h2>
        <p className="max-w-[66ch] type-ui text-ink-soft">{approval.why}</p>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          {writer
            ? "You wrote it, so someone else on the team approves it here. Then it can be applied."
            : operator.role === "Viewer"
              ? `${plan.plan.createdBy} wrote it. An operator or owner other than them approves it here.`
              : `${plan.plan.createdBy} wrote it. Read the steps below; approving lets it be applied and changes nothing yet.`}
        </p>
      </div>
      {!writer && operator.role !== "Viewer" ? (
        <Button className="self-start" disabled={approve.isPending} onClick={() => approve.mutate()}>
          Approve this plan
        </Button>
      ) : null}
    </section>
  )
}

function PlanPage() {
  const { planId } = Route.useParams()
  const navigate = useNavigate()
  const view = useQuery(planQuery(planId))
  const [all, setAll] = React.useState(false)
  const [failure, setFailure] = React.useState<string | null>(null)

  const act = (run: (id: string) => Promise<void>) => ({
    mutationFn: () => run(planId),
    onMutate: () => setFailure(null),
    onError: (error: Error) => setFailure(error.message),
  })
  const cancel = useMutation(act(cancelPlan))
  const discard = useMutation({ ...act(deletePlan), onSuccess: () => navigate({ to: "/changes" }) })
  // Asked for by hand: the server reads from Power BI to answer. The key ties the answer to this plan, so another plan starts without one.
  const rights = useMutation({ mutationKey: ["plans", "rights", planId], mutationFn: () => checkPlanRights(planId) })

  // What a plan changed is on every other screen too. Once it stops, they read the fleet again.
  const status = view.data?.plan.status
  const wasRunning = React.useRef(false)
  React.useEffect(() => {
    if (status === "Running") wasRunning.current = true
    else if (status && wasRunning.current) {
      wasRunning.current = false
      void fleetChanged()
    }
  }, [status])

  if (view.isPending) {
    return (
      <Frame>
        <Skeleton className="h-72 w-full max-w-5xl" />
      </Frame>
    )
  }

  if (view.isError || !view.data) {
    return (
      <Frame>
        {view.isError ? (
          <EmptyState icon={ServerOffIcon} tone="critical" title="Could not read this plan" className="max-w-3xl">
            The server did not answer. Reload the page to try again.
          </EmptyState>
        ) : (
          <EmptyState icon={SearchXIcon} title="No such plan" className="max-w-3xl">
            It may have been a draft that was thrown away. Go back to Changes to see the plans there are.
          </EmptyState>
        )}
      </Frame>
    )
  }

  const data = view.data
  const { plan, steps } = data
  const shown = all ? steps : steps.slice(0, PAGE)
  const waves = plan.waves > 1
  const settled = plan.done + plan.failed + plan.skipped
  // Only where a plan could go on to change Power BI itself is there a right to lack.
  const canCheck = Boolean(data.real) && !data.locked && !data.refusal && (plan.status === "Draft" || data.canContinue)

  return (
    <Frame>
      <header className="flex flex-col gap-3">
        <div className="flex flex-wrap items-center gap-3">
          <h1 className="type-title">{plan.title}</h1>
          <StatusBadge {...PLAN_STATUS[plan.status]} />
          <Badge variant="outline">{PLAN_KIND[plan.kind]}</Badge>
        </div>
        <p className="max-w-[66ch] type-ui text-ink-soft">
          {plan.status === "Draft"
            ? "This is the whole change, step by step. Nothing has been done: a draft changes nothing until it is applied."
            : plan.status === "Running"
              ? "The steps are being carried out in order. It is safe to leave this page; the plan goes on, and survives a restart of the server."
              : plan.status === "Succeeded"
                ? "Every step was carried out. The fleet is read again after a plan, so the result shows on the other screens once that import has finished."
                : (plan.detail ?? "The plan has stopped. The steps already carried out stay as they are.")}
        </p>
        <p className="type-caption text-ink-muted">
          Written {when(plan.createdAt)} by {plan.createdBy}
          {plan.startedAt ? ` · started ${when(plan.startedAt)}` : ""}
          {plan.finishedAt ? ` · stopped ${when(plan.finishedAt)}` : ""}
        </p>
      </header>

      {data.locked ? (
        <LockNotice id="lock" reason={data.lockReason} />
      ) : data.refusal ? (
        <RefusalNotice id="lock" reason={data.refusal} />
      ) : data.real && (plan.status === "Draft" || data.canContinue) ? (
        <LimitNotice limit={data.limit} />
      ) : null}
      {failure ? (
        <div className="max-w-3xl">
          <FormError>{failure}</FormError>
        </div>
      ) : null}

      <Approval plan={data} onError={setFailure} />

      {plan.status === "Draft" || data.canContinue || data.canCancel ? (
        <div className="flex flex-wrap items-center gap-3">
          {plan.status === "Draft" ? <GoButton plan={data} verb="apply" onError={setFailure} /> : null}
          {data.canContinue ? <GoButton plan={data} verb="continue" onError={setFailure} /> : null}
          {data.canCancel ? (
            <Button variant="outline" disabled={cancel.isPending} onClick={() => cancel.mutate()}>
              {plan.status === "Running" ? "Stop after this step" : "Cancel the rest"}
            </Button>
          ) : null}
          {canCheck ? (
            <Button variant="outline" disabled={rights.isPending} onClick={() => rights.mutate()}>
              {rights.isPending ? "Checking rights" : rights.data ? "Check rights again" : "Check rights"}
            </Button>
          ) : null}
          {data.canDelete ? (
            <Button variant="ghost" disabled={discard.isPending} onClick={() => discard.mutate()}>
              Throw this draft away
            </Button>
          ) : null}
        </div>
      ) : null}

      {canCheck && rights.isError ? (
        <div className="max-w-3xl">
          <FormError>Could not check the rights. {rights.error.message}</FormError>
        </div>
      ) : canCheck && rights.data ? (
        <RightsList rights={rights.data} />
      ) : null}

      {/* Offered once a rollout is over. While it could still go on, the reason it cannot be taken back is said instead. */}
      {data.rollback && (data.rollback.possible || plan.status === "Paused" || plan.status === "Failed") ? (
        <Rollback planId={planId} rollback={data.rollback} />
      ) : null}

      {data.notes.length > 0 ? (
        <section aria-labelledby="notes" className="flex max-w-3xl flex-col gap-2">
          <h2 id="notes" className="type-subtitle">
            Know before applying
          </h2>
          <ul className="flex list-disc flex-col gap-1.5 pl-5 type-ui text-ink-soft marker:text-ink-muted">
            {data.notes.map((note) => (
              <li key={note} className="max-w-[70ch]">
                {note}
              </li>
            ))}
          </ul>
        </section>
      ) : null}

      <section aria-labelledby="steps" className="flex max-w-6xl flex-col gap-4">
        <h2 id="steps" className="type-subtitle">
          Steps
        </h2>
        <Figures
          figures={[
            { label: "Steps", value: plan.steps },
            { label: "Done", value: plan.done },
            { label: "Failed", value: plan.failed, tone: "critical" },
            { label: "Skipped", value: plan.skipped, tone: "attention" },
            { label: "Remove something", value: data.destructive, tone: "attention" },
          ]}
        />
        {waves ? <WaveTrack waves={wavesOf(steps, plan.status)} aria-label="Waves of this rollout" className="max-w-5xl" /> : null}
        {plan.status === "Running" && !waves ? (
          <Progress
            value={plan.steps === 0 ? 0 : (settled / plan.steps) * 100}
            aria-label={`${settled} of ${plan.steps} steps settled`}
            className="max-w-3xl"
          />
        ) : null}

        <Sheet>
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead className="text-right">#</TableHead>
                {waves ? <TableHead className="text-right">Wave</TableHead> : null}
                <TableHead>What it does</TableHead>
                <TableHead>For</TableHead>
                <TableHead>State</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {shown.map((step) => (
                <TableRow key={step.ordinal} data-state={step.status}>
                  <TableCell className="text-right type-data text-ink-muted" data-numeric>
                    {step.ordinal}
                  </TableCell>
                  {waves ? (
                    <TableCell className="text-right type-data" data-numeric>
                      {step.wave}
                    </TableCell>
                  ) : null}
                  <TableCell>
                    <CellText className="max-w-[64ch] type-ui text-ink">
                      {step.summary}
                      {step.destructive ? (
                        <Badge variant="outline" className="ml-2 border-critical-line text-critical-fg">
                          Removes
                        </Badge>
                      ) : null}
                    </CellText>
                  </TableCell>
                  <TableCell>
                    {step.customer ? <CustomerLink customer={step.customer} /> : (step.customerName ?? <span className="text-ink-muted">Whole fleet</span>)}
                  </TableCell>
                  <TableCell>
                    <div className="flex flex-col items-start gap-1">
                      <StatusBadge size="sm" {...STEP_STATUS[step.status]} />
                      {step.error ? <CellText className="max-w-[40ch] min-w-[20ch] type-caption text-ink-soft">{step.error}</CellText> : null}
                    </div>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Sheet>
        {steps.length > shown.length ? (
          <div className="flex flex-wrap items-center gap-3 type-ui text-ink-soft">
            <span data-numeric>
              Showing the first {shown.length.toLocaleString("en")} of {steps.length.toLocaleString("en")} steps.
            </span>
            <Button variant="link" onClick={() => setAll(true)}>
              Show all
            </Button>
          </div>
        ) : null}
      </section>
    </Frame>
  )
}
