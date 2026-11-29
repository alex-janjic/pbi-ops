import { motion } from "motion/react"
import type * as React from "react"
import { useStill } from "../../lib/motion"

const EASE = [0.16, 1, 0.3, 1] as const

interface RevealProps {
  children: React.ReactNode
  className?: string
  /** Seconds. Use multiples of 0.06 to stagger siblings. */
  delay?: number
  /** Travel distance in px. */
  y?: number
}

/**
 * The system's entrance: content rises, sharpens and inks in as it enters the
 * viewport, once. It starts dimmed, never invisible, so a page that is printed,
 * captured or read before its observers fire still shows everything. With reduced motion, or motion switched off, it is simply there.
 */
function Reveal({ children, className, delay = 0, y = 16 }: RevealProps) {
  const still = useStill()
  if (still) return <div className={className}>{children}</div>

  return (
    <motion.div
      className={className}
      initial={{ opacity: 0.28, y, filter: "blur(5px)" }}
      whileInView={{ opacity: 1, y: 0, filter: "blur(0px)" }}
      viewport={{ once: true, margin: "0px 0px -8% 0px" }}
      transition={{ duration: 0.72, delay, ease: EASE }}
    >
      {children}
    </motion.div>
  )
}

export { Reveal, EASE }
