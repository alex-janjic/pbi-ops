import { createFileRoute, Outlet, redirect } from "@tanstack/react-router"
import { sessionQuery } from "@/lib/api"
import { AppShell } from "@/shell/app-shell"

/**
 * Every admin screen sits inside the shell, and only for a signed-in operator.
 * The server enforces that on every request; this guard only decides where to send the browser.
 */
export const Route = createFileRoute("/_app")({
  beforeLoad: async ({ context }) => {
    const session = await context.queryClient.ensureQueryData(sessionQuery)
    if (session.setupRequired) throw redirect({ to: "/setup" })
    if (!session.operator) throw redirect({ to: "/sign-in" })
    return { operator: session.operator }
  },
  component: () => (
    <AppShell>
      <Outlet />
    </AppShell>
  ),
})
