import { CheckIcon, CopyIcon } from "lucide-react"
import * as React from "react"
import { cn } from "../../lib/utils"

/** An identifier the operator may need elsewhere: workspace ID, hash, correlation ID. */
function IdChip({ value, label, className, ...props }: { value: string; label?: string } & React.ComponentProps<"span">) {
  const [copied, setCopied] = React.useState(false)

  React.useEffect(() => {
    if (!copied) return
    const t = window.setTimeout(() => setCopied(false), 1400)
    return () => window.clearTimeout(t)
  }, [copied])

  return (
    <span
      data-slot="id-chip"
      className={cn("inline-flex h-6 max-w-full items-center border border-line bg-mist-soft text-ink-soft", className)}
      {...props}
    >
      <code className="truncate px-1.5 type-data">{value}</code>
      <button
        type="button"
        aria-label={copied ? "Copied" : `Copy ${label ?? "value"}`}
        onClick={() => {
          void navigator.clipboard?.writeText(value)
          setCopied(true)
        }}
        className="grid size-6 shrink-0 place-items-center border-l border-line text-ink-muted transition-colors duration-(--dur-fast) hover:bg-mist hover:text-ink"
      >
        {copied ? <CheckIcon aria-hidden className="size-3 animate-pop text-healthy-fg" /> : <CopyIcon aria-hidden className="size-3" />}
      </button>
    </span>
  )
}

export { IdChip }
