import { cn } from "@pbi-ops/ui"
import { MoonIcon, SunIcon } from "lucide-react"
import type { Theme } from "@/lib/use-theme"

/** Light and dark, as two square cells. Sits on the rail. */
export function ThemeSwitch({ theme, onChange }: { theme: Theme; onChange: (t: Theme) => void }) {
  return (
    <div role="group" aria-label="Theme" className="flex border border-rail-line p-0.5">
      {(["light", "dark"] as const).map((t) => (
        <button
          key={t}
          type="button"
          aria-pressed={theme === t}
          onClick={() => onChange(t)}
          className={cn(
            "flex h-8 flex-1 items-center justify-center gap-1.5 px-3 type-caption font-medium capitalize transition-colors duration-(--dur-fast) ease-out focus-visible:outline-brand",
            theme === t ? "bg-rail-fg text-rail" : "text-rail-muted hover:text-rail-fg"
          )}
        >
          {t === "light" ? <SunIcon aria-hidden className="size-3.5" /> : <MoonIcon aria-hidden className="size-3.5" />}
          {t}
        </button>
      ))}
    </div>
  )
}
