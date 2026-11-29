import { QueryClientProvider } from "@tanstack/react-query"
import { createRouter, RouterProvider } from "@tanstack/react-router"
import { StrictMode } from "react"
import { createRoot } from "react-dom/client"
import "./app.css"
import { queryClient, setSessionLostHandler } from "./lib/api"
import { routeTree } from "./routeTree.gen"

const router = createRouter({
  routeTree,
  context: { queryClient },
  defaultPreload: "intent",
  // Guards read the session before a screen renders; never show a stale screen while they do.
  defaultPreloadStaleTime: 0,
  scrollRestoration: true,
})

// When the server says the session ended, re-run the route guards: they send the operator to sign-in.
setSessionLostHandler(() => void router.invalidate())

declare module "@tanstack/react-router" {
  interface Register {
    router: typeof router
  }
}

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <RouterProvider router={router} />
    </QueryClientProvider>
  </StrictMode>
)
