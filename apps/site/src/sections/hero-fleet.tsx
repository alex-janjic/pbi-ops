import { cn, FLEET_CELL_CLASS, type FleetStatus, motionIsOff, StatusBadge, type Wave, WaveTrack } from "@pbi-ops/ui"
import { ArrowRightIcon } from "lucide-react"
import * as React from "react"

/*
 * The hero scene: a simulated fleet of 500 takes a release by itself, wave by
 * wave, then starts over. It is a sheet that runs off the panel's right and
 * bottom edges, not a card floating in it. Everything here is invented data. With motion off it rests
 * on the finished rollout.
 *
 * It plays a rollout the way the product runs one: a first wave of 5, a stop
 * until someone continues, then waves of 200. A step that fails stops the
 * rollout before the next wave; continuing tries that step again.
 */

const CELLS = 500
/** Customers that do not have the report. A rollout to the customers that have it leaves them out. */
const LEFT_OUT = 11
const FIRST_WAVE = 5
const WAVE_SIZE = 200
const LABELS = ["First", "Second", "Third", "Last"]
const LOOP = 21500

interface Slot {
  wave: number
  tFront: number
  tRun: number
  tDone: number
  /** True for the one customer whose publish fails the first time. */
  fails: boolean
}

function mulberry32(seed: number) {
  let a = seed
  return () => {
    a = (a + 0x6d2b79f5) | 0
    let t = Math.imul(a ^ (a >>> 15), 1 | a)
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296
  }
}

/** When each wave starts, in ms from the top of the loop, and how long its front takes to cross it. */
const WAVE_START = [900, 5200, 9000, 14800]
const WAVE_SPREAD = [540, 1800, 1800, 1200]
/** The first wave is done and the rollout waits for a person. */
const PAUSE_AT = 3300
const CONTINUE_AT = 5000
/** The third wave is done with one failure, so the rollout has stopped. */
const STOP_AT = 12700
/** Someone continues: the failed step runs again, then the last wave goes out. */
const RETRY_AT = 14000
const RETRY_TAKES = 700

function buildSchedule(): (Slot | null)[] {
  const random = mulberry32(42)
  const order = Array.from({ length: CELLS }, (_, i) => i).sort(() => random() - 0.5)
  const targets = order.slice(LEFT_OUT)
  const slots: (Slot | null)[] = Array.from({ length: CELLS }, () => null)

  let cursor = 0
  for (let w = 0; w < 4; w++) {
    // The first customers go alone; the rest follow in equal groups, each swept top to bottom.
    const size = w === 0 ? FIRST_WAVE : WAVE_SIZE
    const members = targets.slice(cursor, cursor + size).sort((a, b) => a - b)
    cursor += members.length
    members.forEach((index, rank) => {
      const tFront = WAVE_START[w]! + (rank / Math.max(1, members.length - 1)) * WAVE_SPREAD[w]! + random() * 130
      const tRun = tFront + 320
      const tDone = tRun + 480 + random() * 820
      slots[index] = { wave: w, tFront, tRun, tDone, fails: w === 2 && rank === 57 }
    })
  }
  return slots
}

const EVENTS: { at: number; status: FleetStatus; label: string; text: string }[] = [
  { at: PAUSE_AT, status: "action", label: "Waiting for you", text: "The first wave is done. Check it, then continue with the rest." },
  { at: CONTINUE_AT, status: "running", label: "Continued", text: "Wave 2 of 4: the next 200 customers." },
  { at: 8800, status: "succeeded", label: "Wave 2 done", text: "200 of 200 published." },
  { at: STOP_AT, status: "failed", label: "Stopped", text: "Wave 3: 1 step failed and 1 was skipped. Nothing after it was started." },
  { at: RETRY_AT, status: "running", label: "Continued", text: "Trying again from the step that failed." },
  { at: 17800, status: "succeeded", label: "Rollout finished", text: "489 customers have 1.2.0. The other 11 never had this report." },
]

const Cell = React.memo(function Cell({ status, front }: { status: FleetStatus; front: boolean }) {
  return (
    <span
      className={cn(
        "aspect-square w-full transition-[transform,background-color] duration-(--dur-base) ease-out",
        front ? "z-10 scale-125 bg-brand" : FLEET_CELL_CLASS[status]
      )}
    />
  )
})

export function HeroFleet() {
  const schedule = React.useMemo(buildSchedule, [])
  const still = React.useMemo(motionIsOff, [])
  const [now, setNow] = React.useState(still ? LOOP - 1 : 0)
  const ref = React.useRef<HTMLDivElement>(null)

  React.useEffect(() => {
    if (still) return
    let timer = 0
    let origin = performance.now()
    let visible = true
    const tick = () => {
      if (visible) setNow((performance.now() - origin) % LOOP)
      timer = window.setTimeout(tick, 70)
    }
    // Stop the clock while the scene is off screen.
    const observer = new IntersectionObserver(([entry]) => {
      const next = Boolean(entry?.isIntersecting)
      if (next && !visible) origin = performance.now()
      visible = next
    })
    if (ref.current) observer.observe(ref.current)
    tick()
    return () => {
      window.clearTimeout(timer)
      observer.disconnect()
    }
  }, [still])

  const waves: Wave[] = LABELS.map((label) => ({ label, size: 0, done: 0, failed: 0, state: "pending" }))
  const cells = schedule.map((slot) => {
    if (!slot) return { status: "skipped" as FleetStatus, front: false }
    const wave = waves[slot.wave]!
    wave.size++
    if (now >= slot.tDone) {
      if (slot.fails && now < RETRY_AT) {
        wave.done++
        wave.failed = (wave.failed ?? 0) + 1
        return { status: "failed" as FleetStatus, front: false }
      }
      // Continuing runs the failed step again; until it settles the wave is not done.
      if (slot.fails && now < RETRY_AT + RETRY_TAKES) return { status: "running" as FleetStatus, front: false }
      wave.done++
      return { status: "succeeded" as FleetStatus, front: false }
    }
    if (now >= slot.tRun) return { status: "running" as FleetStatus, front: false }
    return { status: "pending" as FleetStatus, front: now >= slot.tFront }
  })
  waves.forEach((wave, i) => {
    // A wave that settled with a failure is where the rollout stopped.
    if (wave.done === wave.size) wave.state = wave.failed ? "stopped" : "done"
    else if (now >= WAVE_START[i]!) wave.state = "running"
    else if (i === 1 && now >= PAUSE_AT) wave.state = "gate"
  })

  const event = [...EVENTS].reverse().find((e) => now >= e.at)

  return (
    <div
      ref={ref}
      role="img"
      aria-label="Animation: a release rolls out across a simulated fleet of customers in four waves. It waits for a person after the first wave, and stops when a step fails until someone continues."
      className="flex w-full flex-col gap-5 rounded-tl-xl bg-surface p-5 shadow-raise sm:p-6 lg:pr-12 lg:pb-10"
    >
      <div aria-hidden className="flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
        <div className="flex items-center gap-2.5">
          <span className="size-2.5 bg-brand" />
          <span className="type-ui font-semibold">standard-reporting</span>
          <span className="flex items-center gap-1.5 type-data text-ink-soft">
            1.1.0
            <ArrowRightIcon className="size-3.5" />
            <span className="font-semibold text-ink">1.2.0</span>
          </span>
        </div>
        <span className="border border-line-strong px-1.5 py-0.5 type-label text-ink-soft">Simulated fleet</span>
      </div>

      <div aria-hidden>
        <WaveTrack waves={waves} />
      </div>

      <div aria-hidden className="grid grid-cols-[repeat(25,minmax(0,1fr))] gap-[2px] sm:grid-cols-[repeat(32,minmax(0,1fr))] sm:gap-[3px]">
        {cells.map((cell, i) => (
          <Cell key={i} status={cell.status} front={cell.front} />
        ))}
      </div>

      <div aria-hidden className="flex min-h-7 items-center gap-3 border-t border-line pt-4">
        {event ? (
          <div key={event.at} className="flex animate-rise flex-wrap items-center gap-x-3 gap-y-1.5">
            <StatusBadge status={event.status} label={event.label} size="sm" />
            <span className="type-caption text-ink-soft">{event.text}</span>
          </div>
        ) : (
          <span className="type-caption text-ink-muted">489 of 500 customers have this report. Release 1.2.0 is uploaded.</span>
        )}
      </div>
    </div>
  )
}
