import type { ChangeStepStatus, CreatePlanRequest, PlanKind, PlanStatus } from "@pbi-ops/api-client"
import { Button, type FleetStatus } from "@pbi-ops/ui"
import { useMutation } from "@tanstack/react-query"
import { useNavigate } from "@tanstack/react-router"
import { LockIcon, ShieldAlertIcon } from "lucide-react"
import type * as React from "react"
import { createPlan } from "@/lib/api"

/** What each kind of plan is called. */
export const PLAN_KIND: Record<PlanKind, string> = {
  Onboard: "Onboarding",
  Offboard: "Offboarding",
  Rollout: "Fleet rollout",
  Rebind: "Rebind",
  Repair: "Repair",
  Rollback: "Rollback",
}

/** A plan's state, in the design system's states. A draft has changed nothing and says so. */
export const PLAN_STATUS: Record<PlanStatus, { status: FleetStatus; label: string }> = {
  Draft: { status: "pending", label: "Draft" },
  Running: { status: "running", label: "Running" },
  Paused: { status: "paused", label: "Paused" },
  Succeeded: { status: "succeeded", label: "Succeeded" },
  Failed: { status: "failed", label: "Failed" },
  Cancelled: { status: "skipped", label: "Cancelled" },
}

export const STEP_STATUS: Record<ChangeStepStatus, { status: FleetStatus; label: string }> = {
  Pending: { status: "pending", label: "Pending" },
  Running: { status: "running", label: "Running" },
  Done: { status: "succeeded", label: "Done" },
  Failed: { status: "failed", label: "Failed" },
  Skipped: { status: "skipped", label: "Skipped" },
}

/**
 * Says that plans here change Power BI itself, and within what limit. It is shown wherever a change
 * could be started, so nobody applies a plan here thinking nothing can happen.
 */
export function LimitNotice({ limit }: { limit?: string | null }) {
  return (
    <div className="flex max-w-3xl items-start gap-3 rounded-md border border-attention-line bg-attention-bg p-4">
      <span className="grid size-9 shrink-0 place-items-center bg-surface text-attention-fg">
        <ShieldAlertIcon aria-hidden className="size-4.5" />
      </span>
      <div className="flex flex-col gap-1">
        <h2 className="type-ui font-semibold text-ink">Applying changes Power BI</h2>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          Plans here are carried out in Power BI itself, not in a demo.{" "}
          {limit
            ? `${limit} A plan that reaches further stays locked.`
            : "They can change what is in the capacities in scope, and nothing outside them."}{" "}
          Applying one asks you to type what it changes first.
        </p>
      </div>
    </div>
  )
}

/** Says why this one plan cannot be applied although others can. */
export function RefusalNotice({ reason, id }: { reason: string; id?: string }) {
  return (
    <div id={id} className="flex max-w-3xl items-start gap-3 rounded-md border border-neutral-line bg-neutral-bg p-4">
      <span className="grid size-9 shrink-0 place-items-center bg-surface text-ink">
        <LockIcon aria-hidden className="size-4.5" />
      </span>
      <div className="flex flex-col gap-1">
        <h2 className="type-ui font-semibold text-ink">This plan stays locked</h2>
        <p className="max-w-[62ch] type-ui text-ink-soft">{reason} It can still be read, so you can see what it would do.</p>
      </div>
    </div>
  )
}

/** Says, wherever a change could be started, that this connection cannot be changed and why. */
export function LockNotice({ reason, id }: { reason: string | null | undefined; id?: string }) {
  return (
    <div id={id} className="flex max-w-3xl items-start gap-3 rounded-md border border-neutral-line bg-neutral-bg p-4">
      <span className="grid size-9 shrink-0 place-items-center bg-surface text-ink">
        <LockIcon aria-hidden className="size-4.5" />
      </span>
      <div className="flex flex-col gap-1">
        <h2 className="type-ui font-semibold text-ink">Applying is locked</h2>
        <p className="max-w-[62ch] type-ui text-ink-soft">
          {reason ?? "This connection cannot be changed."} Plans can still be written and read, so you can see what a
          change would do before anyone is able to make it.
        </p>
      </div>
    </div>
  )
}

/**
 * Writes a plan and opens it. Writing a plan changes nothing, so this needs no confirmation;
 * what the plan would do is read on the page it opens.
 */
export function PlanButton({
  request,
  children,
  hint,
  variant = "outline",
  size = "sm",
}: {
  request: Omit<CreatePlanRequest, "onboard"> & { onboard?: CreatePlanRequest["onboard"] }
  children: React.ReactNode
  /** Said beside the button until the server has answered. */
  hint: string
  variant?: React.ComponentProps<typeof Button>["variant"]
  size?: React.ComponentProps<typeof Button>["size"]
}) {
  const navigate = useNavigate()
  const plan = useMutation({
    mutationFn: () => createPlan({ onboard: null, ...request }),
    onSuccess: (result) => {
      if ("plan" in result) void navigate({ to: "/changes/$planId", params: { planId: result.plan.plan.id } })
    },
  })
  // Why no plan could be written, in the server's own words.
  const refused = plan.data && "errors" in plan.data ? Object.values(plan.data.errors)[0]?.[0] : null

  return (
    <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
      <Button variant={variant} size={size} disabled={plan.isPending} onClick={() => plan.mutate()}>
        {children}
      </Button>
      <span role={refused || plan.isError ? "alert" : undefined} className="max-w-[62ch] type-caption text-ink-muted">
        {refused ?? (plan.isError ? "The server did not answer. Try again." : hint)}
      </span>
    </div>
  )
}
