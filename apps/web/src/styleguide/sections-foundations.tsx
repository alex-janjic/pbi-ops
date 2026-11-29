import {
  Button,
  cn,
  type FleetStatus,
  NumberTicker,
  Reveal,
  Skeleton,
  STATUS,
  StatusBadge,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { RotateCcwIcon } from "lucide-react"
import * as React from "react"
import { Block, Ruled, RuledCell, Section, Token } from "./section"
import { type Theme, useToken } from "@/lib/use-theme"

/* ---------------------------------- Colour --------------------------------- */

interface Role {
  name: string
  token: string
  swatch: string
  job: string
  why: string
  /** What is true in the dark theme, where this token's value is different in kind. */
  whyDark?: string
}

const ROLES: Role[] = [
  {
    name: "Ink",
    token: "--ink",
    swatch: "bg-ink",
    job: "Text, the rail, the primary button.",
    why: "Dark blue-green is a low-arousal hue that people read as stable and safe. The surfaces an operator touches most are the calmest ones.",
    whyDark:
      "In the dark theme ink flips to a warm near-white and the deep blue-green moves underneath, into the ground. The calm hue is still the one the eye rests on most.",
  },
  {
    name: "Signal yellow",
    token: "--brand",
    swatch: "bg-brand",
    job: "The mark, selection, the moving front of a rollout, the moment something completes.",
    why: "Yellow is the brightest hue the eye sees, so it wins attention before anything else. That only works while it is rare: inside the app keep it under two percent of a screen. The landing page may give it one whole region, once.",
  },
  {
    name: "Fleet blue",
    token: "--blue",
    swatch: "bg-blue",
    job: "Links, focus rings, running work.",
    why: "Blue is the hue most consistently rated trustworthy and competent. Here it means one thing: you can act on this, or it is acting now.",
  },
  {
    name: "Canvas",
    token: "--canvas",
    swatch: "bg-canvas",
    job: "The app's ground.",
    why: "A warm off-white glares less than pure white across a long shift. It stays close to neutral so state colours read true against it.",
    whyDark:
      "In the dark theme the ground is a deep blue-green, not black. It keeps the palette's calm hue and holds state colours without the glare of pure black against bright text.",
  },
  {
    name: "Paper",
    token: "--paper",
    swatch: "bg-paper",
    job: "The landing page's ground.",
    why: "The same ground with more of the brand yellow in it. Warmer reads as more welcoming, which is the landing page's job and not the dashboard's.",
    whyDark: "The landing page's dark ground: one step lighter and greener than the app's canvas, so the two surfaces still feel related and still feel different.",
  },
  {
    name: "Mist",
    token: "--mist",
    swatch: "bg-mist",
    job: "Panels, hover, the dot-grid ground behind vignettes.",
    why: "A quiet green-grey with low contrast against canvas. It separates regions without drawing a box around them.",
    whyDark: "A slightly lifted blue-green with low contrast against canvas. It separates regions without drawing a box around them.",
  },
]

function RoleRow({ role, theme }: { role: Role; theme: Theme }) {
  const value = useToken(role.token, theme)
  return (
    <div className="grid grid-cols-[3.5rem_1fr] gap-x-5 gap-y-2 bg-surface p-5 md:grid-cols-[3.5rem_13rem_1fr]">
      <span aria-hidden className={cn("size-14 border border-line", role.swatch)} />
      <div className="flex flex-col gap-1">
        <h4 className="type-ui font-semibold">{role.name}</h4>
        <Token>{role.token}</Token>
        <Token>{value}</Token>
      </div>
      <div className="col-span-2 flex max-w-[68ch] flex-col gap-1 md:col-span-1">
        <p className="type-ui font-medium">{role.job}</p>
        <p className="type-ui text-ink-soft">{theme === "dark" && role.whyDark ? role.whyDark : role.why}</p>
      </div>
    </div>
  )
}

const TONES: { name: string; solid: string; statuses: FleetStatus[]; why: string }[] = [
  {
    name: "Green: healthy",
    solid: "bg-healthy-solid",
    statuses: ["healthy", "succeeded"],
    why: "The learned signal for safe. It appears only when observed state matches desired state and the telemetry is fresh.",
  },
  {
    name: "Blue: running",
    solid: "bg-running-solid",
    statuses: ["running"],
    why: "In motion and in hand. The dot pulses, so running is the only state that moves.",
  },
  {
    name: "Orange: needs you",
    solid: "bg-attention-solid",
    statuses: ["warning", "action"],
    why: "Orange asks for a look without the alarm red sets off. It is for things a person can fix calmly.",
  },
  {
    name: "Red: failed",
    solid: "bg-critical-solid",
    statuses: ["unhealthy", "failed"],
    why: "Red raises arousal and avoidance, so it is spent only on failure and on destructive actions. If red is on screen, something is wrong.",
  },
  {
    name: "No colour: no knowledge",
    solid: "bg-neutral-solid",
    statuses: ["blocked", "paused", "skipped", "pending", "unknown"],
    why: "Absent colour means absent activity or absent information. Unknown is hatched and dashed so it can never pass for healthy.",
  },
]

const FIELDS = [
  { name: "Observe", token: "--field-blue", cls: "bg-field-blue", note: "Discover and adopt, read-only." },
  { name: "Deploy", token: "--field-yellow", cls: "bg-field-yellow", note: "Release in waves." },
  { name: "Monitor", token: "--field-teal", cls: "bg-field-teal", note: "Health and refresh." },
  { name: "Repair", token: "--field-coral", cls: "bg-field-coral", note: "Drift and reconciliation." },
]

const SHARE = [
  { label: "Canvas and surface", pct: 70, cls: "bg-canvas", text: "text-ink" },
  { label: "Ink", pct: 17, cls: "bg-ink", text: "text-ink-inverse" },
  { label: "Mist", pct: 8, cls: "bg-mist", text: "text-ink" },
  { label: "Blue", pct: 3, cls: "bg-blue", text: "" },
  { label: "Yellow", pct: 2, cls: "bg-brand", text: "" },
]

export function ColourSection({ theme }: { theme: Theme }) {
  return (
    <Section
      id="colour"
      title={
        <>
          Five hues. <strong className="font-semibold">Each has one job.</strong>
        </>
      }
      lead="The palette comes from the Microsoft data family: Fabric's teal, Power BI's yellow, Azure's blue. The assignments come from how people read colour, so an operator never has to learn what a colour means here."
    >
      <Block title="Roles">
        <Ruled>
          {ROLES.map((role) => (
            <RoleRow key={role.token} role={role} theme={theme} />
          ))}
        </Ruled>
      </Block>

      <Block
        title="Proportion"
        note="A working screen is mostly ground and ink. Colour is what is left over, which is why it reads as a signal."
      >
        <div className="flex h-12 overflow-hidden rounded-md border border-line" role="img" aria-label="Share of a typical screen: canvas and surface 70%, ink 17%, mist 8%, blue 3%, yellow 2%">
          {SHARE.map((s) => (
            <div key={s.label} className={cn("flex items-center px-3", s.cls, s.text)} style={{ width: `${s.pct}%` }}>
              {s.pct >= 8 ? (
                <span className="truncate type-caption font-medium">
                  {s.label} <span className="type-data">{s.pct}%</span>
                </span>
              ) : null}
            </div>
          ))}
        </div>
        <p className="mt-2 type-caption text-ink-muted">Blue 3% and yellow 2% are the two slivers on the right.</p>
      </Block>

      <Block
        title="State"
        note="Five tones cover every deployment, health and rollout state. A state is always tone, icon and label together; colour alone never carries meaning."
      >
        <Ruled className="md:grid-cols-2 xl:grid-cols-5">
          {TONES.map((tone) => (
            <RuledCell key={tone.name}>
              <div className="flex items-center gap-2.5">
                <span aria-hidden className={cn("size-4", tone.solid)} />
                <h4 className="type-ui font-semibold">{tone.name}</h4>
              </div>
              <div className="flex flex-wrap gap-1.5">
                {tone.statuses.map((s) => (
                  <StatusBadge key={s} status={s} />
                ))}
              </div>
              <p className="type-ui text-ink-soft">{tone.why}</p>
            </RuledCell>
          ))}
        </Ruled>

        <div className="mt-6 overflow-hidden rounded-md border border-line bg-surface">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead className="w-44">State</TableHead>
                <TableHead>What it means</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {(Object.keys(STATUS) as FleetStatus[]).map((s) => (
                <TableRow key={s}>
                  <TableCell>
                    <StatusBadge status={s} />
                  </TableCell>
                  <TableCell className="whitespace-normal text-ink-soft">{STATUS[s].meaning}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      </Block>

      <Block
        title="Fields"
        note="Four pastel fields name the four stages of the lifecycle. On the landing page a field owns a whole region; in the app it only ever appears as a tag."
      >
        <div className="grid grid-cols-2 overflow-hidden rounded-md lg:grid-cols-4">
          {FIELDS.map((f) => (
            <div key={f.name} className={cn("flex min-h-40 flex-col justify-between p-5 text-field-ink", f.cls)}>
              <code className="type-data text-field-ink-soft">{f.token}</code>
              <div>
                <h4 className="type-title font-normal">{f.name}</h4>
                <p className="type-ui text-field-ink-soft">{f.note}</p>
              </div>
            </div>
          ))}
        </div>
      </Block>
    </Section>
  )
}

/* ----------------------------------- Type ---------------------------------- */

const TYPE = [
  { role: "Display", spec: "400 / 44–72px / 1.08 / −0.022em", cls: "type-display", sample: "One release, five hundred workspaces." },
  { role: "Headline", spec: "400 / 32–48px / 1.14 / −0.016em", cls: "type-headline", sample: "Read first, write second." },
  { role: "Title", spec: "600 / 24px / 1.25", cls: "type-title", sample: "Fleet overview" },
  { role: "Subtitle", spec: "600 / 18px / 1.4", cls: "type-subtitle", sample: "Rollout waves" },
  { role: "Lead", spec: "400 / 20px / 1.5", cls: "type-lead", sample: "Adopt an existing workspace without deleting or recreating anything." },
  { role: "Body", spec: "400 / 16px / 1.55", cls: "type-body", sample: "Discovery is paged and never changes Power BI. You review the differences before you adopt." },
  { role: "UI", spec: "400 / 14px / 1.45", cls: "type-ui", sample: "The default for everything inside the app: table cells, form fields, menus." },
  { role: "Caption", spec: "400 / 13px / 1.4", cls: "type-caption text-ink-muted", sample: "Last synced 4 minutes ago" },
  { role: "Label", spec: "500 / 12px / 1.3 / 0.01em", cls: "type-label", sample: "production" },
  { role: "Data", spec: "Cascadia Mono 400 / 13px / tabular", cls: "type-data", sample: "ws_8f3c2a71  1.2.0  sha256:9b1de4…c07a" },
]

export function TypeSection() {
  return (
    <Section
      id="type"
      title={
        <>
          One grotesk, <strong className="font-semibold">one mono.</strong>
        </>
      }
      lead="Schibsted Grotesk sets everything people read. Large sizes stay at regular weight and let size do the work. Cascadia Mono, the face from Microsoft's own terminal, is kept for things that are data: IDs, hashes, versions, counts."
    >
      <div className="divide-y divide-line border-y border-line">
        {TYPE.map((t) => (
          <div key={t.role} className="grid items-baseline gap-x-8 gap-y-2 py-5 md:grid-cols-[11rem_1fr]">
            <div className="flex flex-col gap-0.5">
              <span className="type-ui font-semibold">{t.role}</span>
              <Token>{t.spec}</Token>
            </div>
            <p className={cn("min-w-0 break-words", t.cls)}>{t.sample}</p>
          </div>
        ))}
      </div>
    </Section>
  )
}

/* ------------------------------ Shape and depth ----------------------------- */

const RADII = [
  { name: "Control", value: "0", cls: "rounded-none", use: "Buttons, inputs, selects, tabs, grid cells" },
  { name: "xs", value: "2px", cls: "rounded-xs", use: "Checkboxes, menu items, skeletons" },
  { name: "sm", value: "4px", cls: "rounded-sm", use: "Badges, tooltips" },
  { name: "Container", value: "8px", cls: "rounded-md", use: "Cards, tables, popovers, toasts" },
  { name: "lg", value: "12px", cls: "rounded-lg", use: "Dialogs" },
  { name: "Bubble", value: "24px", cls: "rounded-xl", use: "Vignette frames on the landing page" },
]

const SPACE = [4, 8, 12, 16, 20, 24, 32, 48, 64, 96]

export function ShapeSection() {
  return (
    <Section
      id="shape"
      title={
        <>
          Square where you act. <strong className="font-semibold">Soft where you read.</strong>
        </>
      }
      lead="Controls are square, like cells in a matrix. Containers get a small corner so the eye can tell holding from doing. Surfaces are flat; a shadow appears only when something leaves the page."
    >
      <Block title="Corners">
        <Ruled className="grid-cols-2 md:grid-cols-3 xl:grid-cols-6">
          {RADII.map((r) => (
            <RuledCell key={r.name}>
              <span aria-hidden className={cn("h-16 w-full border border-ink bg-mist", r.cls)} />
              <div className="flex flex-col gap-0.5">
                <span className="type-ui font-semibold">
                  {r.name} <Token>{r.value}</Token>
                </span>
                <span className="type-caption text-ink-muted">{r.use}</span>
              </div>
            </RuledCell>
          ))}
        </Ruled>
      </Block>

      <Block title="Depth and texture">
        <div className="grid gap-6 md:grid-cols-2 xl:grid-cols-4">
          {[
            { name: "Flat", token: "border + surface", cls: "border border-line bg-surface", use: "The default for everything at rest." },
            { name: "Raise", token: "--shadow-raise", cls: "bg-surface shadow-raise", use: "A card inside a vignette; a row being dragged." },
            { name: "Float", token: "--shadow-float", cls: "bg-surface-raised shadow-float", use: "Menus, popovers, dialogs, toasts." },
          ].map((d) => (
            <div key={d.name} className="flex flex-col gap-3">
              <div className="grid h-28 place-items-center bg-mist-soft p-6">
                <span aria-hidden className={cn("h-full w-full rounded-md", d.cls)} />
              </div>
              <div className="flex flex-col gap-0.5">
                <span className="type-ui font-semibold">
                  {d.name} <Token>{d.token}</Token>
                </span>
                <span className="type-caption text-ink-muted">{d.use}</span>
              </div>
            </div>
          ))}
          <div className="flex flex-col gap-3">
            <div className="grid h-28 grid-cols-2">
              <span aria-hidden className="dot-grid bg-mist" />
              <span aria-hidden className="hatch bg-neutral-bg" />
            </div>
            <div className="flex flex-col gap-0.5">
              <span className="type-ui font-semibold">
                Dot grid and hatch <Token>dot-grid, hatch</Token>
              </span>
              <span className="type-caption text-ink-muted">Dots: one per customer, the ground for vignettes. Hatch: unknown.</span>
            </div>
          </div>
        </div>
      </Block>

      <Block title="Spacing" note="A 4px base. Inside a component use 4 to 16; 20 is the padding of cards and ruled cells; between components 24 to 32; between sections 64 to 96.">
        <div className="flex flex-wrap items-end gap-x-5 gap-y-4">
          {SPACE.map((s) => (
            <div key={s} className="flex flex-col items-start gap-2">
              <span aria-hidden className="bg-ink" style={{ width: s, height: s }} />
              <Token>{s}</Token>
            </div>
          ))}
        </div>
      </Block>
    </Section>
  )
}

/* ---------------------------------- Motion --------------------------------- */

const EASES = [
  { name: "ease-out", value: "cubic-bezier(0.16, 1, 0.3, 1)", use: "Entrances and anything answering a click." },
  { name: "ease-soft", value: "cubic-bezier(0.25, 1, 0.5, 1)", use: "Small hovers and colour shifts." },
  { name: "ease-in-out", value: "cubic-bezier(0.65, 0, 0.35, 1)", use: "Things that travel and stay on screen: a field changing colour." },
]

const DURATIONS = [
  { name: "--dur-instant", value: "90ms", use: "Row hover" },
  { name: "--dur-fast", value: "150ms", use: "Buttons, inputs, tabs" },
  { name: "--dur-base", value: "240ms", use: "Cells, popovers, small reveals" },
  { name: "--dur-slow", value: "420ms", use: "Progress, panels" },
  { name: "--dur-scene", value: "720ms", use: "Entrances, field changes" },
]

export function MotionSection() {
  const [run, setRun] = React.useState(0)
  const [go, setGo] = React.useState(false)

  React.useEffect(() => {
    setGo(false)
    const frame = requestAnimationFrame(() => requestAnimationFrame(() => setGo(true)))
    return () => cancelAnimationFrame(frame)
  }, [run])

  return (
    <Section
      id="motion"
      title={
        <>
          Everything decelerates <strong className="font-semibold">into place.</strong>
        </>
      }
      lead="Motion here does two jobs: it shows where something came from, and it shows that work is happening. Nothing bounces, nothing loops for decoration, and all of it switches off under reduced motion."
    >
      <Block title="Easing">
        <div className="flex flex-col gap-5">
          {EASES.map((e) => (
            <div key={e.name} className="grid items-center gap-x-8 gap-y-2 md:grid-cols-[16rem_1fr]">
              <div className="flex flex-col gap-0.5">
                <span className="type-ui font-semibold">{e.name}</span>
                <Token>{e.value}</Token>
                <span className="type-caption text-ink-muted">{e.use}</span>
              </div>
              <div className="dot-grid relative h-10 bg-mist [--dot-gap:20px]">
                <span
                  aria-hidden
                  className="absolute top-2 size-6 bg-ink"
                  style={{
                    left: go ? "calc(100% - 2rem)" : "0.5rem",
                    transition: go ? `left 900ms ${e.value}` : "none",
                  }}
                />
              </div>
            </div>
          ))}
          <Button variant="outline" size="sm" className="self-start" onClick={() => setRun((n) => n + 1)}>
            <RotateCcwIcon aria-hidden />
            Replay
          </Button>
        </div>
      </Block>

      <Block title="Durations">
        <div className="overflow-hidden rounded-md border border-line bg-surface">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>Token</TableHead>
                <TableHead>Value</TableHead>
                <TableHead>Use</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {DURATIONS.map((d) => (
                <TableRow key={d.name}>
                  <TableCell>
                    <Token>{d.name}</Token>
                  </TableCell>
                  <TableCell className="type-data">{d.value}</TableCell>
                  <TableCell className="text-ink-soft">{d.use}</TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      </Block>

      <Block title="Primitives">
        <Ruled className="md:grid-cols-2 xl:grid-cols-4">
          <RuledCell label="Reveal: rise, sharpen, settle">
            <div key={run} className="flex flex-col gap-2">
              {["Discover", "Adopt", "Deploy"].map((word, i) => (
                <Reveal key={word} delay={i * 0.06}>
                  <span className="block bg-mist px-3 py-2 type-ui font-medium">{word}</span>
                </Reveal>
              ))}
            </div>
            <p className="type-caption text-ink-muted">Stagger siblings by 60ms. Once per element.</p>
          </RuledCell>

          <RuledCell label="Number ticker">
            <NumberTicker key={run} value={500} className="type-display leading-none" />
            <p className="type-caption text-ink-muted">Counts up the first time it is seen. For a figure that is the point of the section.</p>
          </RuledCell>

          <RuledCell label="Running">
            <div className="flex flex-col gap-4">
              <StatusBadge status="running" />
              <div className="h-3 animate-march bg-[repeating-linear-gradient(90deg,var(--running-solid)_0_4px,var(--running-fg)_4px_8px)]" />
            </div>
            <p className="type-caption text-ink-muted">A pulse for one thing in flight, marching stripes for a wave in flight.</p>
          </RuledCell>

          <RuledCell label="Loading">
            <div className="flex flex-col gap-2">
              <Skeleton className="h-4 w-3/4" />
              <Skeleton className="h-4 w-full" />
              <Skeleton className="h-4 w-1/2" />
            </div>
            <p className="type-caption text-ink-muted">Skeletons take the shape of what is coming. No spinners over empty space.</p>
          </RuledCell>
        </Ruled>
      </Block>
    </Section>
  )
}
