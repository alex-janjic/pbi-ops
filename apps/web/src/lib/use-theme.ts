import * as React from "react"

export type Theme = "light" | "dark"

const KEY = "pbi-ops-theme"

export function useTheme() {
  const [theme, setTheme] = React.useState<Theme>(() =>
    document.documentElement.classList.contains("dark") ? "dark" : "light"
  )

  React.useEffect(() => {
    document.documentElement.classList.toggle("dark", theme === "dark")
    try {
      localStorage.setItem(KEY, theme)
    } catch {
      // Storage can be unavailable; the theme still applies for this visit.
    }
  }, [theme])

  return [theme, setTheme] as const
}

/** Reads a token's live value, so swatches never drift from tokens.css. */
export function useToken(name: string, theme: Theme) {
  const [value, setValue] = React.useState("")
  React.useEffect(() => {
    setValue(getComputedStyle(document.documentElement).getPropertyValue(name).trim())
  }, [name, theme])
  return value
}
