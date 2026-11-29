import * as React from "react"
import { cn } from "../../lib/utils"
import { type FleetStatus, STATUS } from "./status"
import { StatusDot } from "./status-badge"

export interface FleetCell {
  id: string
  name: string
  status: FleetStatus
  /** Shown in the readout, e.g. the release version or the error. */
  detail?: string
  /** The moving front of a rollout: the cell flashes brand yellow before it starts running. */
  front?: boolean
}

/*
 * Each state has its own drawing, not only its own colour, so the grid reads
 * without colour vision: solid, pulsing, half, hollow, hatched, faint.
 */
export const FLEET_CELL_CLASS: Record<FleetStatus, string> = {
  healthy: "bg-healthy-solid",
  succeeded: "bg-healthy-solid",
  running: "bg-running-solid animate-pulse",
  warning: "bg-[linear-gradient(135deg,var(--attention-solid)_50%,var(--attention-bg)_50%)] ring-1 ring-inset ring-attention-solid",
  action: "bg-[linear-gradient(135deg,var(--attention-solid)_50%,var(--attention-bg)_50%)] ring-1 ring-inset ring-attention-solid",
  unhealthy: "bg-critical-bg ring-[3px] ring-inset ring-critical-solid",
  failed: "bg-critical-bg ring-[3px] ring-inset ring-critical-solid",
  blocked: "bg-neutral-solid",
  paused: "bg-neutral-solid",
  skipped: "bg-neutral-bg ring-1 ring-inset ring-neutral-line",
  pending: "bg-cell-idle",
  unknown: "hatch ring-1 ring-inset ring-neutral-line",
}

const Cell = React.memo(function Cell({
  cell,
  index,
  tabbable,
  dimmed,
}: {
  cell: FleetCell
  index: number
  tabbable: boolean
  dimmed: boolean
}) {
  return (
    <button
      type="button"
      data-i={index}
      tabIndex={tabbable ? 0 : -1}
      aria-label={`${cell.name}: ${STATUS[cell.status].label}`}
      className={cn(
        "aspect-square w-full rounded-none transition-[opacity,transform,background-color] duration-(--dur-base) ease-out hover:z-10 hover:scale-125 focus-visible:z-10 focus-visible:scale-125 focus-visible:outline-offset-1",
        cell.front ? "z-10 scale-125 bg-brand" : FLEET_CELL_CLASS[cell.status],
        dimmed && "opacity-15"
      )}
    />
  )
})

interface FleetGridProps extends Omit<React.ComponentProps<"div">, "onSelect"> {
  cells: FleetCell[]
  /** Accessible name for the whole grid, e.g. "Production fleet, 500 customers". */
  label: string
  /** Only these states stay lit; the rest dim. */
  filter?: FleetStatus[]
  onSelect?: (cell: FleetCell) => void
  /**
   * Minimum cell edge in px. 12 fits 500 customers above the fold on a laptop.
   * Set the `--fleet-cell` custom property to override it responsively.
   */
  cellSize?: number
  /** What one cell stands for, as a singular noun. Used in the hint under the grid. */
  unit?: string
}

/**
 * The fleet at a glance: one cell per customer, drawn by state. Arrow keys move
 * between cells; Enter or click selects. The readout names whatever is under
 * the pointer or focus.
 */
function FleetGrid({ cells, label, filter, onSelect, cellSize = 12, unit = "customer", className, ...props }: FleetGridProps) {
  const [active, setActive] = React.useState(0)
  const [inspected, setInspected] = React.useState<number | null>(null)
  const gridRef = React.useRef<HTMLDivElement>(null)

  const indexFrom = (target: EventTarget) => {
    const raw = (target as HTMLElement).closest<HTMLElement>("[data-i]")?.dataset.i
    return raw === undefined ? null : Number(raw)
  }

  const columns = () => {
    const kids = gridRef.current?.children
    if (!kids || kids.length === 0) return 1
    const top = (kids[0] as HTMLElement).offsetTop
    let n = 0
    while (n < kids.length && (kids[n] as HTMLElement).offsetTop === top) n++
    return n
  }

  const onKeyDown = (event: React.KeyboardEvent) => {
    const step: Record<string, number> = {
      ArrowRight: 1,
      ArrowLeft: -1,
      ArrowDown: columns(),
      ArrowUp: -columns(),
    }
    let next: number | null = null
    if (event.key in step) next = active + step[event.key]!
    if (event.key === "Home") next = 0
    if (event.key === "End") next = cells.length - 1
    if (next === null) return
    event.preventDefault()
    next = Math.min(cells.length - 1, Math.max(0, next))
    setActive(next)
    setInspected(next)
    ;(gridRef.current?.children[next] as HTMLElement | undefined)?.focus()
  }

  const shown = inspected === null ? null : cells[inspected]

  return (
    <div data-slot="fleet-grid" className={cn("flex flex-col gap-3", className)} {...props}>
      <div
        ref={gridRef}
        role="group"
        aria-label={label}
        className="grid gap-[3px]"
        style={{ gridTemplateColumns: `repeat(auto-fill, minmax(var(--fleet-cell, ${cellSize}px), 1fr))` }}
        onKeyDown={onKeyDown}
        onMouseOver={(event) => {
          const i = indexFrom(event.target)
          if (i !== null) setInspected(i)
        }}
        onMouseLeave={() => setInspected(null)}
        onFocus={(event) => {
          const i = indexFrom(event.target)
          if (i !== null) {
            setActive(i)
            setInspected(i)
          }
        }}
        onClick={(event) => {
          const i = indexFrom(event.target)
          if (i !== null && cells[i]) onSelect?.(cells[i])
        }}
      >
        {cells.map((cell, i) => (
          <Cell
            key={cell.id}
            cell={cell}
            index={i}
            tabbable={i === active}
            dimmed={Boolean(filter?.length) && !filter!.includes(cell.status)}
          />
        ))}
      </div>

      <p aria-live="polite" className="flex min-h-6 flex-wrap items-center gap-x-2.5 gap-y-1 type-caption text-ink-muted">
        {shown ? (
          <>
            <StatusDot status={shown.status} />
            <span className="font-medium text-ink">{shown.name}</span>
            <span className="type-data">{shown.id}</span>
            <span>{STATUS[shown.status].label}</span>
            {shown.detail ? <span className="type-data">{shown.detail}</span> : null}
          </>
        ) : (
          `Point at a cell, or focus the grid and use the arrow keys, to inspect a ${unit}.`
        )}
      </p>
    </div>
  )
}

interface FleetLegendProps extends Omit<React.ComponentProps<"div">, "onChange"> {
  cells: FleetCell[]
  statuses: FleetStatus[]
  value: FleetStatus[]
  onChange: (next: FleetStatus[]) => void
}

/** Counts per state. Each entry toggles a filter on the grid. */
function FleetLegend({ cells, statuses, value, onChange, className, ...props }: FleetLegendProps) {
  const counts = React.useMemo(() => {
    const map = new Map<FleetStatus, number>()
    for (const cell of cells) map.set(cell.status, (map.get(cell.status) ?? 0) + 1)
    return map
  }, [cells])

  return (
    <div role="group" aria-label="Filter by state" className={cn("flex flex-wrap gap-1.5", className)} {...props}>
      {statuses.map((status) => {
        const on = value.includes(status)
        return (
          <button
            key={status}
            type="button"
            aria-pressed={on}
            onClick={() => onChange(on ? value.filter((s) => s !== status) : [...value, status])}
            className={cn(
              "inline-flex h-7 items-center gap-2 border px-2 type-caption transition-colors duration-(--dur-fast) ease-out",
              on ? "border-ink bg-ink text-ink-inverse" : "border-line-strong bg-surface text-ink-soft hover:border-ink-muted hover:text-ink"
            )}
          >
            <span aria-hidden className={cn("size-2.5", FLEET_CELL_CLASS[status], "animate-none")} />
            {STATUS[status].label}
            <span data-numeric className={cn("type-data", on ? "text-ink-inverse" : "text-ink-muted")}>
              {counts.get(status) ?? 0}
            </span>
          </button>
        )
      })}
    </div>
  )
}

export { FleetGrid, FleetLegend }
