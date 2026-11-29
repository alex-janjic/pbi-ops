import type * as React from "react"
import { cn } from "../../lib/utils"

interface MarqueeProps extends React.ComponentProps<"div"> {
  /** Seconds for one full loop. Slower reads calmer; 40 to 60 suits text. */
  duration?: number
  /** Gap between items, any CSS length. */
  gap?: string
}

/**
 * A slow, continuous band. Pauses under the pointer and under keyboard focus.
 * With reduced motion it becomes a plain scrollable row.
 */
function Marquee({ children, duration = 48, gap = "1rem", className, style, ...props }: MarqueeProps) {
  return (
    <div
      data-slot="marquee"
      className={cn("group/marquee flex overflow-hidden motion-reduce:overflow-x-auto", className)}
      style={{ "--marquee-duration": `${duration}s`, "--marquee-gap": gap, ...style } as React.CSSProperties}
      {...props}
    >
      <div className="flex w-max shrink-0 animate-marquee gap-(--marquee-gap) group-focus-within/marquee:[animation-play-state:paused] group-hover/marquee:[animation-play-state:paused] motion-reduce:animate-none">
        <div className="flex shrink-0 gap-(--marquee-gap)">{children}</div>
        <div aria-hidden className="flex shrink-0 gap-(--marquee-gap) motion-reduce:hidden">
          {children}
        </div>
      </div>
    </div>
  )
}

export { Marquee }
