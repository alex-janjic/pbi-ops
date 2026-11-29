import * as React from "react"
import { cn } from "../../lib/utils"

/** A text field for a value too long for one line. It grows with what is in it, so nothing is hidden off its edge. */
function Textarea({ className, ...props }: React.ComponentProps<"textarea">) {
  return (
    <textarea
      data-slot="textarea"
      className={cn(
        "field-sizing-content min-h-9 w-full min-w-0 resize-none rounded-none border border-input bg-surface px-3 py-1.5 type-ui break-all text-ink transition-[border-color] duration-(--dur-fast) ease-out placeholder:text-ink-muted hover:border-ink-muted",
        "focus-visible:border-blue focus-visible:outline-offset-0",
        "disabled:pointer-events-none disabled:cursor-not-allowed disabled:bg-mist-soft disabled:opacity-60",
        "aria-invalid:border-critical-solid aria-invalid:focus-visible:outline-critical-solid",
        className
      )}
      {...props}
    />
  )
}

export { Textarea }
