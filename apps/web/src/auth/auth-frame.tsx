import { cn, Wordmark } from "@pbi-ops/ui"
import { CheckIcon } from "lucide-react"
import type * as React from "react"

const CELLS = 16 * 7

/** The steps of setup that exist today, in order. A step is added here in the change that builds it. */
export const SETUP_STEPS = ["Owner account", "Connect", "Scope", "Import", "Customers"] as const
export type SetupStep = (typeof SETUP_STEPS)[number]

function Steps({ current }: { current: SetupStep }) {
  const at = SETUP_STEPS.indexOf(current)
  return (
    <ol aria-label="Setup steps" className="flex flex-col gap-1.5">
      {SETUP_STEPS.map((step, i) => (
        <li
          key={step}
          aria-current={i === at ? "step" : undefined}
          className={cn("flex items-center gap-2.5 type-ui", i === at ? "font-medium text-rail-fg" : "text-rail-muted")}
        >
          <span aria-hidden className="grid size-4 place-items-center">
            {i < at ? <CheckIcon className="size-3.5" /> : <span className={cn("size-2", i === at ? "bg-brand" : "bg-rail-hover")} />}
          </span>
          {step}
          {i < at ? <span className="sr-only"> (done)</span> : null}
        </li>
      ))}
    </ol>
  )
}

/**
 * The frame for screens that come before the app: setup and sign-in.
 * Same two parts as the shell (ink rail, canvas column), with the rail wide
 * enough to show what the product is about: one cell per customer.
 */
export function AuthFrame({
  children,
  step,
  wide = false,
}: {
  children: React.ReactNode
  /** Shows the setup steps on the panel, with this one current. */
  step?: SetupStep
  /** For steps that need more room than a form. */
  wide?: boolean
}) {
  return (
    <div className="grid min-h-svh grid-cols-1 grid-rows-[auto_1fr] lg:grid-cols-[minmax(0,5fr)_minmax(0,7fr)] lg:grid-rows-1">
      <aside className="flex flex-col justify-between gap-10 bg-rail px-5 py-4 text-rail-fg sm:px-8 lg:p-10 xl:p-14">
        <Wordmark className="type-body lg:type-subtitle" />

        <div className="hidden flex-col gap-6 lg:flex">
          <p className="max-w-[14ch] type-headline">
            Every customer, <strong className="font-semibold">one cell each.</strong>
          </p>
          {/* A picture of the idea, not of this installation's data. Decoration, so hidden from assistive tech. */}
          <div aria-hidden className="grid w-fit grid-cols-[repeat(16,0.875rem)] gap-[3px]">
            {Array.from({ length: CELLS }, (_, i) => (
              <span key={i} className={cn("aspect-square", i === 0 ? "animate-pop bg-brand" : "bg-rail-hover")} />
            ))}
          </div>
          <p className="max-w-[36ch] type-ui text-rail-muted">
            PBI-Ops shows your whole fleet as one grid: a cell for each customer, drawn by its health.
          </p>
          {step ? <Steps current={step} /> : null}
        </div>

        <p className="hidden type-label font-normal text-rail-muted lg:block">
          An independent open-source project, not affiliated with Microsoft.
        </p>
      </aside>

      <main id="main" className="flex flex-col justify-center px-5 py-10 sm:px-8 lg:px-16 lg:py-14">
        <div className={cn("w-full", wide ? "max-w-xl" : "max-w-md")}>{children}</div>
      </main>
    </div>
  )
}
