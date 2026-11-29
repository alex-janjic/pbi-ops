import { motion, type MotionValue, useScroll, useTransform } from "motion/react"
import * as React from "react"
import { useStill } from "../../lib/motion"
import { cn } from "../../lib/utils"

export interface ScrubSegment {
  text: string
  /** Set the segment in semibold: the second half of the system's heading cadence. */
  strong?: boolean
}

function Word({ progress, range, children }: { progress: MotionValue<number>; range: [number, number]; children: string }) {
  const opacity = useTransform(progress, range, [0.16, 1])
  return <motion.span style={{ opacity }}>{children} </motion.span>
}

/**
 * A statement that inks itself in as it is scrolled through, word by word.
 * Use it once per page, for the sentence the page exists to say. The full
 * sentence is always in the DOM and always readable; only its ink changes.
 */
function ScrubText({
  segments,
  className,
  as: Tag = "p",
}: {
  segments: ScrubSegment[]
  className?: string
  as?: "p" | "h2" | "h3"
}) {
  const ref = React.useRef<HTMLParagraphElement & HTMLHeadingElement>(null)
  const still = useStill()
  const { scrollYProgress } = useScroll({ target: ref, offset: ["start 0.88", "end 0.5"] })

  const words = segments.flatMap((segment) =>
    segment.text.split(" ").map((word) => ({ word, strong: Boolean(segment.strong) }))
  )

  return (
    <Tag ref={ref} className={cn(className)}>
      {words.map((w, i) => {
        const start = i / words.length
        const end = Math.min(1, start + 2.5 / words.length)
        const node = still ? (
          `${w.word} `
        ) : (
          <Word progress={scrollYProgress} range={[start, end]}>
            {w.word}
          </Word>
        )
        return w.strong ? (
          <strong key={i} className="font-semibold">
            {node}
          </strong>
        ) : (
          <React.Fragment key={i}>{node}</React.Fragment>
        )
      })}
    </Tag>
  )
}

export { ScrubText }
