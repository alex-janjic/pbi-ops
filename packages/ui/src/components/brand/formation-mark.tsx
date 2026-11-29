import type * as React from "react"
import { cn } from "../../lib/utils"

/*
 * The formation mark: five cells flying in a chevron, the lead cell lit.
 * Drawn from the fleet-of-cells idea; deliberately not a bar chart and not a
 * four-colour window, so it cannot be mistaken for a Microsoft mark.
 */
function FormationMark({ className, ...props }: React.ComponentProps<"svg">) {
  return (
    <svg
      viewBox="0 0 28 28"
      fill="none"
      aria-hidden
      className={cn("size-7", className)}
      {...props}
    >
      <rect x="2" y="2" width="6" height="6" fill="currentColor" />
      <rect x="11" y="6.5" width="6" height="6" fill="currentColor" />
      <rect x="20" y="11" width="6" height="6" fill="var(--brand)" />
      <rect x="11" y="15.5" width="6" height="6" fill="currentColor" />
      <rect x="2" y="20" width="6" height="6" fill="currentColor" />
    </svg>
  )
}

function Wordmark({ className, ...props }: React.ComponentProps<"span">) {
  return (
    <span className={cn("inline-flex items-center gap-2.5 font-semibold tracking-[-0.01em]", className)} {...props}>
      <FormationMark />
      <span>PBI-Ops</span>
    </span>
  )
}

export { FormationMark, Wordmark }
