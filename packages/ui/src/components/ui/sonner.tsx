import {
  CircleCheckIcon,
  InfoIcon,
  LoaderCircleIcon,
  OctagonXIcon,
  TriangleAlertIcon,
} from "lucide-react"
import type * as React from "react"
import { Toaster as Sonner, type ToasterProps } from "sonner"

/* Pass `theme` from the app's own theme state; this package owns no theme provider. */
const Toaster = ({ theme = "light", ...props }: ToasterProps) => {
  return (
    <Sonner
      theme={theme}
      className="toaster group"
      icons={{
        success: <CircleCheckIcon className="size-4 text-healthy-fg" />,
        info: <InfoIcon className="size-4 text-running-fg" />,
        warning: <TriangleAlertIcon className="size-4 text-attention-fg" />,
        error: <OctagonXIcon className="size-4 text-critical-fg" />,
        loading: <LoaderCircleIcon className="size-4 animate-spin text-running-fg" />,
      }}
      style={
        {
          "--normal-bg": "var(--surface-raised)",
          "--normal-text": "var(--ink)",
          "--normal-border": "var(--line-strong)",
          "--border-radius": "8px",
          fontFamily: "var(--font-sans)",
        } as React.CSSProperties
      }
      toastOptions={{ style: { boxShadow: "var(--shadow-float)" } }}
      {...props}
    />
  )
}

export { Toaster }

export { toast } from "sonner"
