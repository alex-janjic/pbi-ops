import type * as React from "react"
import { cn } from "../../lib/utils"
import { type FleetStatus, STATUS, TONE_CLASSES } from "./status"

interface StatusBadgeProps extends Omit<React.ComponentProps<"span">, "children"> {
  status: FleetStatus
  /** Override the default label, e.g. "Refresh failed". */
  label?: string
  size?: "sm" | "md"
}

/** The one way to show deployment, health or rollout state. */
function StatusBadge({ status, label, size = "md", className, ...props }: StatusBadgeProps) {
  const meta = STATUS[status]
  const tone = TONE_CLASSES[meta.tone]
  const Icon = meta.icon

  return (
    <span
      data-slot="status-badge"
      data-status={status}
      className={cn(
        "inline-flex w-fit shrink-0 items-center gap-1.5 rounded-sm border font-medium whitespace-nowrap",
        size === "md" ? "h-6 px-2 type-caption" : "h-5 px-1.5 type-label",
        tone.badge,
        meta.hatched && "border-dashed",
        className
      )}
      {...props}
    >
      {status === "running" ? (
        <span aria-hidden className="grid size-3.5 place-items-center">
          <span className="size-2 animate-pulse-ring rounded-full bg-running-solid text-running-solid" />
        </span>
      ) : Icon ? (
        <Icon aria-hidden className="size-3.5" strokeWidth={2} />
      ) : null}
      {label ?? meta.label}
    </span>
  )
}

/** A bare state dot for dense rows. Always pair it with visible text nearby. */
function StatusDot({ status, className, ...props }: { status: FleetStatus } & React.ComponentProps<"span">) {
  const meta = STATUS[status]
  return (
    <span
      role="img"
      aria-label={meta.label}
      data-status={status}
      className={cn(
        "inline-block size-2.5 shrink-0 rounded-full",
        meta.hatched ? "hatch border border-neutral-solid" : TONE_CLASSES[meta.tone].solid,
        status === "running" && "animate-pulse-ring text-running-solid",
        status === "pending" && "border border-neutral-solid bg-transparent",
        className
      )}
      {...props}
    />
  )
}

export { StatusBadge, StatusDot }
