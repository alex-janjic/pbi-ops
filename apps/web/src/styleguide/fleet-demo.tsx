import {
  Badge,
  Button,
  type FleetCell,
  FleetGrid,
  FleetLegend,
  type FleetStatus,
  IdChip,
  motionIsOff,
  toast,
  type Wave,
  WaveTrack,
} from "@pbi-ops/ui"
import { ArrowRightIcon, HandIcon, PlayIcon, RotateCcwIcon, SparklesIcon } from "lucide-react"
import * as React from "react"
import { buildFleet, buildPlan, FROM_VERSION, TO_VERSION, type WavePlan } from "./data"

const TICK = 50
const FINAL: FleetStatus[] = ["succeeded", "failed", "action"]
const LEGEND: FleetStatus[] = ["pending", "running", "succeeded", "action", "failed", "blocked", "skipped"]

function useRollout() {
  const initial = React.useMemo(buildFleet, [])
  const plan = React.useMemo(() => buildPlan(initial), [initial])
  const [cells, setCells] = React.useState(initial)
  const [phase, setPhase] = React.useState(0)
  const [running, setRunning] = React.useState(false)
  const timer = React.useRef(0)

  React.useEffect(() => () => window.clearTimeout(timer.current), [])

  const run = () => {
    const wave = plan[phase]
    if (running || !wave) return
    const reduce = motionIsOff()
    const start = performance.now()
    const stage = new Map<number, number>()
    setRunning(true)

    const step = () => {
      const t = reduce ? Number.POSITIVE_INFINITY : performance.now() - start
      const patches: [number, Partial<FleetCell>][] = []
      let finished = true

      for (const m of wave.members) {
        const s = t >= m.tDone ? 3 : t >= m.tRun ? 2 : t >= m.tFront ? 1 : 0
        if (s < 3) finished = false
        if (stage.get(m.index) === s) continue
        stage.set(m.index, s)
        if (s === 1) patches.push([m.index, { front: true }])
        if (s === 2) patches.push([m.index, { front: false, status: "running", detail: `Deploying ${TO_VERSION}` }])
        if (s === 3) patches.push([m.index, { front: false, ...m.outcome }])
      }

      if (patches.length) {
        setCells((prev) => {
          const next = prev.slice()
          for (const [i, patch] of patches) next[i] = { ...next[i]!, ...patch }
          return next
        })
      }

      if (!finished) {
        timer.current = window.setTimeout(step, TICK)
        return
      }

      setRunning(false)
      setPhase(phase + 1)
      const failed = wave.members.filter((m) => m.outcome.status === "failed").length
      const moved = wave.members.filter((m) => m.outcome.status === "succeeded").length
      if (phase === plan.length - 1) {
        toast.success("Rollout finished", {
          description: `${moved} customers moved to ${TO_VERSION} in the final wave. ${wave.members.length - moved} still need you.`,
        })
      } else if (phase === plan.length - 2) {
        toast.warning("Final wave is waiting for approval", {
          description: failed ? `${failed} customer failed in this wave. Review it before you approve.` : undefined,
        })
      }
    }
    step()
  }

  const reset = () => {
    window.clearTimeout(timer.current)
    setCells(initial)
    setPhase(0)
    setRunning(false)
  }

  return { cells, plan, phase, running, run, reset }
}

function toWaves(plan: WavePlan[], cells: FleetCell[], phase: number, running: boolean): Wave[] {
  return plan.map((wave, i) => {
    const done = wave.members.filter((m) => FINAL.includes(cells[m.index]!.status)).length
    const failed = wave.members.filter((m) => cells[m.index]!.status === "failed").length
    let state: Wave["state"] = "pending"
    if (i < phase) state = "done"
    else if (i === phase && running) state = "running"
    else if (i === phase && i === plan.length - 1) state = "gate"
    return { label: wave.label, size: wave.members.length, done, failed, state }
  })
}

/** The system's signature, working: a release washing across 500 simulated customers. */
export function FleetDemo() {
  const { cells, plan, phase, running, run, reset } = useRollout()
  const [filter, setFilter] = React.useState<FleetStatus[]>([])
  const [selected, setSelected] = React.useState<FleetCell | null>(null)

  const complete = phase >= plan.length
  const atGate = phase === plan.length - 1 && !running
  const waves = toWaves(plan, cells, phase, running)

  return (
    <div className="flex flex-col gap-4 rounded-md border border-line bg-surface p-4 sm:gap-6 sm:p-5 lg:p-6">
      <div className="flex flex-wrap items-center justify-between gap-x-6 gap-y-3">
        <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
          <h2 className="type-subtitle">standard-reporting</h2>
          <span className="flex items-center gap-1.5 type-data text-ink-soft">
            {FROM_VERSION}
            <ArrowRightIcon aria-hidden className="size-3.5" />
            <span className="font-semibold text-ink">{TO_VERSION}</span>
          </span>
          <Badge variant="outline">Simulated fleet</Badge>
        </div>

        <div className="flex items-center gap-2">
          {complete ? (
            <span className="inline-flex h-9 animate-spark items-center gap-1.5 bg-brand px-3 type-ui font-medium text-brand-ink">
              <SparklesIcon aria-hidden className="size-4" />
              Rollout finished
            </span>
          ) : (
            <Button data-action="run-wave" variant={atGate ? "default" : "brand"} onClick={run} disabled={running}>
              {atGate ? <HandIcon aria-hidden /> : <PlayIcon aria-hidden />}
              {running ? "Wave running" : atGate ? "Approve final wave" : phase === 0 ? "Run canary wave" : "Run next wave"}
            </Button>
          )}
          <Button variant="ghost" onClick={reset} disabled={phase === 0 && !running}>
            <RotateCcwIcon aria-hidden />
            Reset
          </Button>
        </div>
      </div>

      <WaveTrack waves={waves} aria-label="Rollout waves" />

      <FleetGrid
        cells={cells}
        filter={filter}
        onSelect={setSelected}
        label={`Production fleet, ${cells.length} simulated customers`}
        cellSize={13}
        className="max-sm:[--fleet-cell:11px]"
      />

      <div className="flex flex-wrap items-center justify-between gap-3">
        <FleetLegend cells={cells} statuses={LEGEND} value={filter} onChange={setFilter} />
        {selected ? (
          <span className="flex items-center gap-2 type-caption text-ink-muted">
            Selected
            <IdChip value={selected.id} label="customer slug" />
          </span>
        ) : null}
      </div>
    </div>
  )
}
