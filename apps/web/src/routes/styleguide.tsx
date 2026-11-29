import { createFileRoute } from "@tanstack/react-router"
import { Styleguide } from "@/styleguide/styleguide"

export const Route = createFileRoute("/styleguide")({
  head: () => ({ meta: [{ title: "Design system · PBI-Ops" }] }),
  component: Styleguide,
})
