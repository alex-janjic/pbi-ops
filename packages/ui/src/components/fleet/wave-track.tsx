import { CheckIcon, HandIcon, OctagonXIcon } from "lucide-react"
import type * as React from "react"
import { cn } from "../../lib/utils"

export interface Wave {
  label: string
  /** Customers targeted by this wave. */
  size: number
  /** Customers finished, successfully or not. */
  done: number
  failed?: number
  state: "pending" | "running" | "gate" | "done" | "stopped"
}

const STATE_TEXT: Record<Wave["state"], string> = {
  pending: "Pending",
  running: "Running",
  gate: "Awaiting approval",
  done: "Done",
  stopped: "Stopped",
}

/**
 * A fleet rollout as a row of waves. Segment width grows with wave size on a
 * log scale so a canary of 1 stays readable next to a wave of 469. Ink fills
 * as customers finish; the yellow cell is the moving front. In a container
 * narrower than 28rem the row folds into a two-column grid.
 */
function WaveTrack({ waves, className, ...props }: { waves: Wave[] } & React.ComponentProps<"ol">) {
  return (
    <div className="@container min-w-0">
      <ol data-slot="wave-track" className={cn("grid grid-cols-2 gap-x-3 gap-y-4 @md:flex", className)} {...props}>
        {waves.map((wave, i) => {
          const pct = wave.size === 0 ? 0 : (wave.done / wave.size) * 100
          const failedPct = wave.size === 0 ? 0 : ((wave.failed ?? 0) / wave.size) * 100
          return (
            <li
              key={wave.label}
              data-state={wave.state}
              className="flex min-w-0 flex-col gap-1.5 @md:min-w-[5.75rem]"
              style={{ flexGrow: Math.log2(wave.size + 1) + 1, flexBasis: 0 }}
            >
              <div className="flex items-baseline justify-between gap-2">
                <span
                  className={cn(
                    "truncate type-caption font-medium",
                    wave.state === "pending" ? "text-ink-muted" : "text-ink",
                  )}
                >
                  <span className="type-data text-ink-muted">{i + 1}</span> {wave.label}
                </span>
                <span data-numeric className="type-data text-ink-muted">
                  {wave.done}/{wave.size}
                </span>
              </div>

              <div
                role="progressbar"
                aria-label={`Wave ${i + 1}, ${wave.label}`}
                aria-valuemin={0}
                aria-valuemax={wave.size}
                aria-valuenow={wave.done}
                aria-valuetext={`${wave.done} of ${wave.size}, ${STATE_TEXT[wave.state]}`}
                className="relative h-3 bg-mist"
              >
                <div
                  className={cn(
                    "absolute inset-y-0 left-0 bg-ink transition-[width] duration-(--dur-slow) ease-out",
                    wave.state === "running" &&
                      "animate-march bg-[repeating-linear-gradient(90deg,var(--running-solid)_0_4px,var(--running-fg)_4px_8px)]",
                  )}
                  style={{ width: `${pct}%` }}
                />
                {failedPct > 0 ? (
                  <div
                    className="absolute inset-y-0 bg-critical-solid transition-[width,left] duration-(--dur-slow) ease-out"
                    style={{ left: `${Math.max(0, pct - failedPct)}%`, width: `${failedPct}%` }}
                  />
                ) : null}
                {wave.state === "running" ? (
                  <div
                    aria-hidden
                    className="absolute inset-y-0 w-3 -translate-x-1/2 bg-brand transition-[left] duration-(--dur-slow) ease-out"
                    style={{ left: `${Math.min(pct, 100)}%` }}
                  />
                ) : null}
              </div>

              <span
                className={cn(
                  "inline-flex flex-wrap items-center gap-x-1.5 gap-y-0.5 type-label",
                  wave.state === "gate" && "text-attention-fg",
                  wave.state === "running" && "text-running-fg",
                  wave.state === "stopped" && "text-critical-fg",
                  wave.state === "done" && "text-ink-soft",
                  wave.state === "pending" && "text-ink-muted",
                )}
              >
                {wave.state === "gate" ? <HandIcon aria-hidden className="size-3" /> : null}
                {wave.state === "done" ? <CheckIcon aria-hidden className="size-3" /> : null}
                {wave.state === "stopped" ? <OctagonXIcon aria-hidden className="size-3" /> : null}
                <span className="whitespace-nowrap">{STATE_TEXT[wave.state]}</span>
                {wave.failed ? <span className="whitespace-nowrap text-critical-fg">{wave.failed} failed</span> : null}
              </span>
            </li>
          )
        })}
      </ol>
    </div>
  )
}

export { WaveTrack }
