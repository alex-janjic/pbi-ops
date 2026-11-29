import * as React from "react"
import { cn } from "../../lib/utils"

export type FieldColor = "yellow" | "teal" | "blue" | "coral"

export interface StoryStep {
  id: string
  title: string
  body: string
  field: FieldColor
  visual: React.ReactNode
}

const FIELD: Record<FieldColor, string> = {
  yellow: "bg-field-yellow",
  teal: "bg-field-teal",
  blue: "bg-field-blue",
  coral: "bg-field-coral",
}

/**
 * The pinned story. A side panel stays put while the visuals scroll past; the
 * panel's field colour, number and copy change with the step in view. Use it
 * only for a real sequence, where the order is the information.
 *
 * Below `lg` it unpins into a plain stack, one field per step.
 */
function StickyStory({ steps, className, ...props }: { steps: StoryStep[] } & React.ComponentProps<"div">) {
  const [active, setActive] = React.useState(0)
  const visuals = React.useRef<(HTMLElement | null)[]>([])

  React.useEffect(() => {
    const observer = new IntersectionObserver(
      (entries) => {
        for (const entry of entries) {
          if (entry.isIntersecting) setActive(Number((entry.target as HTMLElement).dataset.step))
        }
      },
      { rootMargin: "-45% 0px -45% 0px" }
    )
    for (const el of visuals.current) if (el) observer.observe(el)
    return () => observer.disconnect()
  }, [steps.length])

  const current = steps[active] ?? steps[0]
  if (!current) return null

  return (
    <div data-slot="sticky-story" className={cn("lg:grid lg:grid-cols-[minmax(17rem,2fr)_5fr]", className)} {...props}>
      <div
        className={cn(
          "sticky top-0 hidden h-svh flex-col justify-between p-8 text-field-ink transition-colors duration-(--dur-scene) ease-in-out lg:flex",
          FIELD[current.field]
        )}
      >
        <ol className="flex flex-col gap-2">
          {steps.map((step, i) => (
            <li key={step.id}>
              <button
                type="button"
                aria-current={i === active ? "step" : undefined}
                onClick={() => visuals.current[i]?.scrollIntoView({ behavior: "smooth", block: "center" })}
                className={cn(
                  "flex items-center gap-2.5 text-left type-body transition-[color,font-weight] duration-(--dur-base)",
                  i === active ? "font-semibold text-field-ink" : "text-field-ink-soft hover:text-field-ink"
                )}
              >
                <span
                  aria-hidden
                  className={cn(
                    "size-2 bg-field-ink transition-[opacity,transform] duration-(--dur-base) ease-out",
                    i === active ? "scale-100 opacity-100" : "scale-0 opacity-0"
                  )}
                />
                {step.title}
              </button>
            </li>
          ))}
        </ol>

        <div key={current.id} className="flex animate-rise flex-col gap-3">
          <span data-numeric className="type-title font-normal">
            {String(active + 1).padStart(2, "0")}
          </span>
          <h3 className="type-headline">{current.title}</h3>
          <p className="max-w-[34ch] type-body text-field-ink-soft">{current.body}</p>
        </div>
      </div>

      <div className="flex flex-col">
        {steps.map((step, i) => (
          <section
            key={step.id}
            ref={(el) => {
              visuals.current[i] = el
            }}
            data-step={i}
            aria-label={step.title}
            className="flex flex-col"
          >
            <div className={cn("flex flex-col gap-2 p-6 text-field-ink lg:hidden", FIELD[step.field])}>
              <span data-numeric className="type-subtitle font-normal">
                {String(i + 1).padStart(2, "0")}
              </span>
              <h3 className="type-title">{step.title}</h3>
              <p className="type-body text-field-ink-soft">{step.body}</p>
            </div>
            <div className="dot-grid grid place-items-center bg-mist p-6 lg:min-h-[64svh] lg:p-12">{step.visual}</div>
          </section>
        ))}
      </div>
    </div>
  )
}

export { StickyStory }
