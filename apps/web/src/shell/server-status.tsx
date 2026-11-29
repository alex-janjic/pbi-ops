import { type FleetStatus, StatusDot } from "@pbi-ops/ui"
import { type ServerState, useServerState } from "@/lib/api"

const COPY: Record<ServerState["kind"], { status: FleetStatus; label: string }> = {
  checking: { status: "pending", label: "Connecting to server" },
  unreachable: { status: "failed", label: "Server unreachable" },
  "database-down": { status: "failed", label: "Database unavailable" },
  ready: { status: "healthy", label: "Server connected" },
}

/** Always visible on the rail, so a server that went away is never a surprise. */
export function ServerStatus({ compact = false }: { compact?: boolean }) {
  const state = useServerState()
  const { status, label } = COPY[state.kind]
  const version = "status" in state ? state.status.version : null

  return (
    <p role="status" data-server={state.kind} className="flex items-center gap-2 type-caption text-rail-fg">
      <StatusDot status={status} aria-hidden="true" className="size-2" />
      <span className={compact ? "sr-only sm:not-sr-only" : undefined}>{label}</span>
      {version && !compact ? <span className="ml-auto type-data text-rail-muted">{version}</span> : null}
    </p>
  )
}
