import { useReducedMotion } from "motion/react"

/**
 * True when motion should be skipped: the visitor asked the OS for reduced
 * motion, or the page was opened with `data-motion="off"` on <html> (used for
 * screenshots and visual-regression captures, where entrances must be settled).
 */
export function motionIsOff() {
  if (typeof window === "undefined") return true
  return (
    document.documentElement.dataset.motion === "off" ||
    window.matchMedia("(prefers-reduced-motion: reduce)").matches
  )
}

/** Hook form of `motionIsOff`, reactive to the OS setting. */
export function useStill() {
  const reduce = useReducedMotion()
  return Boolean(reduce) || motionIsOff()
}
