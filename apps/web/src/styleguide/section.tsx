import { cn } from "@pbi-ops/ui"
import type * as React from "react"

interface SectionProps {
  id: string
  /** Regular-weight line, then a semibold line: the system's heading cadence. */
  title: React.ReactNode
  lead: React.ReactNode
  children: React.ReactNode
  className?: string
}

export function Section({ id, title, lead, children, className }: SectionProps) {
  return (
    <section
      id={id}
      aria-labelledby={`${id}-heading`}
      className={cn("border-t border-line px-5 pt-20 pb-16 sm:px-8 lg:px-12 lg:pt-28 lg:pb-24", className)}
    >
      <h2 id={`${id}-heading`} className="max-w-[22ch] type-headline">
        {title}
      </h2>
      <p className="mt-4 max-w-[62ch] type-lead text-ink-soft">{lead}</p>
      <div className="mt-14 flex flex-col gap-16">{children}</div>
    </section>
  )
}

interface BlockProps {
  title: string
  note?: React.ReactNode
  children: React.ReactNode
  className?: string
}

export function Block({ title, note, children, className }: BlockProps) {
  return (
    <div className={className}>
      <h3 className="type-subtitle">{title}</h3>
      {note ? <p className="mt-1.5 max-w-[68ch] type-body text-ink-soft">{note}</p> : null}
      <div className="mt-6">{children}</div>
    </div>
  )
}

/** A hairline-ruled matrix: the system's way to lay out peers without cards. */
export function Ruled({ children, className }: { children: React.ReactNode; className?: string }) {
  return (
    <div className={cn("grid gap-px overflow-hidden rounded-md border border-line bg-line", className)}>{children}</div>
  )
}

export function RuledCell({
  label,
  children,
  className,
}: {
  label?: string
  children: React.ReactNode
  className?: string
}) {
  return (
    <div className={cn("flex min-w-0 flex-col gap-4 bg-surface p-5", className)}>
      {label ? <h4 className="type-caption font-medium text-ink-muted">{label}</h4> : null}
      {children}
    </div>
  )
}

export function Token({ children }: { children: React.ReactNode }) {
  return <code className="type-data text-ink-muted">{children}</code>
}
