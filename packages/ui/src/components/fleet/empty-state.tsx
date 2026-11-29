import type { LucideIcon } from "lucide-react"
import type * as React from "react"
import { cn } from "../../lib/utils"

interface EmptyStateProps extends React.ComponentProps<"div"> {
  icon: LucideIcon
  title: string
  /** Say what is missing and what to do next. */
  children: React.ReactNode
  action?: React.ReactNode
  tone?: "neutral" | "critical" | "attention"
}

/** For empty, failed-to-load and unsupported regions. Never leave a region blank. */
function EmptyState({ icon: Icon, title, children, action, tone = "neutral", className, ...props }: EmptyStateProps) {
  return (
    <div
      data-slot="empty-state"
      className={cn("flex flex-col items-start gap-3 rounded-md border border-dashed border-line-strong p-5", className)}
      {...props}
    >
      <span
        className={cn(
          "grid size-9 place-items-center",
          tone === "neutral" && "bg-mist text-ink",
          tone === "critical" && "bg-critical-bg text-critical-fg",
          tone === "attention" && "bg-attention-bg text-attention-fg"
        )}
      >
        <Icon aria-hidden className="size-4.5" />
      </span>
      <div className="flex max-w-[52ch] flex-col gap-1">
        <h4 className="type-ui font-semibold text-ink">{title}</h4>
        <p className="type-ui text-ink-soft">{children}</p>
      </div>
      {action}
    </div>
  )
}

export { EmptyState }
