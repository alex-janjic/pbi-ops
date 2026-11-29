import { cn } from "@pbi-ops/ui"
import { MessageSquareWarningIcon } from "lucide-react"
import { useServerState } from "@/lib/api"

/** Where PBI-Ops is developed. Change it here if the project moves. */
export const ISSUES_URL = "https://github.com/alex-janjic/pbi-ops/issues"

/**
 * Opens GitHub's choice of issue forms in a new tab, with the running version filled in where the form asks for it.
 * Nothing about the estate is sent: the person writes the issue themselves.
 */
export function issueLink(version: string | null) {
  return version ? `${ISSUES_URL}/new/choose?version=${encodeURIComponent(version)}` : `${ISSUES_URL}/new/choose`
}

export function ReportIssue({ compact = false }: { compact?: boolean }) {
  const state = useServerState()
  const version = "status" in state ? state.status.version : null

  return (
    <a
      href={issueLink(version)}
      target="_blank"
      rel="noopener noreferrer"
      aria-label={compact ? "Report an issue on GitHub (opens in a new tab)" : undefined}
      className={cn(
        "flex h-8 shrink-0 items-center gap-1.5 type-caption font-medium text-rail-muted transition-colors duration-(--dur-fast) ease-out hover:bg-rail-hover hover:text-rail-fg focus-visible:outline-brand",
        compact ? "px-2" : "-mx-2 self-start px-2"
      )}
    >
      <MessageSquareWarningIcon aria-hidden className="size-3.5" />
      <span className={compact ? "sr-only" : undefined}>Report an issue</span>
      {compact ? null : <span className="sr-only"> on GitHub (opens in a new tab)</span>}
    </a>
  )
}
