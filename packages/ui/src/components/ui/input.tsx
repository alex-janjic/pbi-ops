import * as React from "react"
import { cn } from "../../lib/utils"

function Input({ className, type, ...props }: React.ComponentProps<"input">) {
  return (
    <input
      type={type}
      data-slot="input"
      className={cn(
        "h-9 w-full min-w-0 rounded-none border border-input bg-surface px-3 type-ui text-ink transition-[border-color] duration-(--dur-fast) ease-out placeholder:text-ink-muted hover:border-ink-muted",
        "focus-visible:border-blue focus-visible:outline-offset-0",
        "disabled:pointer-events-none disabled:cursor-not-allowed disabled:bg-mist-soft disabled:opacity-60",
        "aria-invalid:border-critical-solid aria-invalid:focus-visible:outline-critical-solid",
        "file:inline-flex file:h-7 file:border-0 file:bg-transparent file:type-ui file:font-medium file:text-ink",
        className
      )}
      {...props}
    />
  )
}

export { Input }
