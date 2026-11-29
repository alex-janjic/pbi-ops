import { Button, EmptyState, TooltipProvider } from "@pbi-ops/ui"
import type { QueryClient } from "@tanstack/react-query"
import { createRootRouteWithContext, HeadContent, Outlet, useRouter } from "@tanstack/react-router"
import { ServerOffIcon } from "lucide-react"
import * as React from "react"
import { AuthFrame } from "@/auth/auth-frame"
import { sessionQuery } from "@/lib/api"

export const Route = createRootRouteWithContext<{ queryClient: QueryClient }>()({
  component: () => (
    <TooltipProvider delayDuration={200}>
      <HeadContent />
      <Outlet />
    </TooltipProvider>
  ),
  errorComponent: ServerUnreachable,
})

/**
 * Shown when a screen could not even learn who is signed in, which in practice
 * means the server is down. It keeps trying, so the operator does not have to.
 */
function ServerUnreachable() {
  const router = useRouter()
  const { queryClient } = Route.useRouteContext()

  const retry = React.useCallback(async () => {
    await queryClient.resetQueries({ queryKey: sessionQuery.queryKey })
    await router.invalidate()
  }, [queryClient, router])

  React.useEffect(() => {
    const timer = window.setInterval(() => void retry(), 5_000)
    return () => window.clearInterval(timer)
  }, [retry])

  return (
    <AuthFrame>
      <h1 className="sr-only">PBI-Ops</h1>
      <EmptyState
        icon={ServerOffIcon}
        tone="critical"
        title="Cannot reach the PBI-Ops server"
        action={
          <Button variant="outline" onClick={() => void retry()}>
            Try again
          </Button>
        }
      >
        The page loaded, but the server behind it did not answer. Start it with{" "}
        <code className="type-data">npm run dev:server</code>. This page tries again every few seconds.
      </EmptyState>
    </AuthFrame>
  )
}
