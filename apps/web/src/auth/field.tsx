import { Input } from "@pbi-ops/ui"
import * as React from "react"

interface FieldProps extends Omit<React.ComponentProps<typeof Input>, "id"> {
  label: string
  /** Shown under the field when there is no error. */
  hint?: React.ReactNode
  /** Shown under the field, in place of the hint, and read out when it appears. */
  error?: string
  /** A control inside the field's right edge, such as show/hide for a password. */
  trailing?: React.ReactNode
}

/** A labelled input with its hint and error wired up for assistive tech. */
export function Field({ label, hint, error, trailing, className, ...input }: FieldProps) {
  const id = React.useId()
  const noteId = `${id}-note`

  return (
    <div className="flex flex-col gap-1.5">
      <label htmlFor={id} className="type-ui font-medium text-ink">
        {label}
      </label>
      <div className="relative">
        <Input
          id={id}
          aria-invalid={error ? true : undefined}
          aria-describedby={error || hint ? noteId : undefined}
          className={className}
          {...input}
        />
        {trailing ? <div className="absolute inset-y-0 right-0 flex items-center pr-1">{trailing}</div> : null}
      </div>
      {error ? (
        <p id={noteId} role="alert" className="type-caption text-critical-fg">
          {error}
        </p>
      ) : hint ? (
        <p id={noteId} className="type-caption text-ink-muted">
          {hint}
        </p>
      ) : null}
    </div>
  )
}
