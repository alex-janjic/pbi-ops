import { useInView } from "motion/react"
import * as React from "react"
import { useStill } from "../../lib/motion"
import { cn } from "../../lib/utils"

interface NumberTickerProps extends Omit<React.ComponentProps<"span">, "children"> {
  value: number
  /** Milliseconds. */
  duration?: number
  format?: (n: number) => string
}

const easeOutExpo = (t: number) => (t === 1 ? 1 : 1 - 2 ** (-10 * t))

/** Counts up to a value the first time it is seen, then follows later changes. */
function NumberTicker({ value, duration = 1100, format = (n) => n.toLocaleString("en-US"), className, ...props }: NumberTickerProps) {
  const ref = React.useRef<HTMLSpanElement>(null)
  const inView = useInView(ref, { once: true })
  const reduce = useStill()
  const [shown, setShown] = React.useState(value)
  const from = React.useRef(0)

  React.useEffect(() => {
    if (!inView) return
    if (reduce) {
      setShown(value)
      from.current = value
      return
    }
    const start = performance.now()
    const origin = from.current
    let frame = 0
    const tick = (now: number) => {
      const t = Math.min(1, (now - start) / duration)
      setShown(Math.round(origin + (value - origin) * easeOutExpo(t)))
      if (t < 1) frame = requestAnimationFrame(tick)
      else from.current = value
    }
    frame = requestAnimationFrame(tick)
    return () => {
      cancelAnimationFrame(frame)
      from.current = value
    }
  }, [value, inView, reduce, duration])

  return (
    <span ref={ref} data-numeric className={cn("tabular-nums", className)} {...props}>
      {format(shown)}
    </span>
  )
}

export { NumberTicker }
