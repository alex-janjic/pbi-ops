import { OctagonXIcon } from "lucide-react"
import type * as React from "react"

/** An error that belongs to the whole form, not one field. */
export function FormError({ children }: { children: React.ReactNode }) {
  return (
    <p role="alert" className="flex items-start gap-2 rounded-sm border border-critical-line bg-critical-bg px-3 py-2 type-ui text-critical-fg">
      <OctagonXIcon aria-hidden className="mt-0.5 size-4 shrink-0" />
      <span>{children}</span>
    </p>
  )
}

export const TOO_MANY_ATTEMPTS = "Too many attempts. Wait a minute, then try again."
export const SERVER_UNREACHABLE = "The server did not answer. Check that it is running, then try again."
