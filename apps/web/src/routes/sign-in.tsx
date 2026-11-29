import { Button } from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, redirect, useRouter } from "@tanstack/react-router"
import * as React from "react"
import { AuthFrame } from "@/auth/auth-frame"
import { Field } from "@/auth/field"
import { FormError, SERVER_UNREACHABLE, TOO_MANY_ATTEMPTS } from "@/auth/form-error"
import { PasswordField } from "@/auth/password-field"
import { api, queryClient, sessionQuery } from "@/lib/api"

/** Why a sign-in through the organisation's provider did not end in a session. */
const SSO_OUTCOME: Record<string, string> = {
  refused: "You signed in, but you are not someone who may use this installation. Ask one of its owners to add you.",
  failed: "The sign-in with your organisation did not complete. Try again.",
}

export const Route = createFileRoute("/sign-in")({
  head: () => ({ meta: [{ title: "Sign in · PBI-Ops" }] }),
  validateSearch: (search: Record<string, unknown>): { sso?: string } => ({
    sso: typeof search.sso === "string" && search.sso in SSO_OUTCOME ? search.sso : undefined,
  }),
  beforeLoad: async ({ context }) => {
    const session = await context.queryClient.ensureQueryData(sessionQuery)
    if (session.setupRequired) throw redirect({ to: "/setup" })
    if (session.operator) throw redirect({ to: "/" })
  },
  component: SignIn,
})

function SignIn() {
  const router = useRouter()
  const { sso: outcome } = Route.useSearch()
  const session = useQuery(sessionQuery)
  const sso = session.data?.sso
  const [failure, setFailure] = React.useState<string | null>(outcome ? SSO_OUTCOME[outcome] : null)

  const signIn = useMutation({
    mutationFn: async (body: { email: string; password: string }) => {
      const result = await api.POST("/api/session", { body }).catch(() => null)
      if (!result) throw new Error(SERVER_UNREACHABLE)
      const { data, response } = result
      if (data) return data
      if (response.status === 401) throw new Error("That email and password do not match an account.")
      if (response.status === 429) throw new Error(TOO_MANY_ATTEMPTS)
      throw new Error(`The server answered ${response.status}. Try again.`)
    },
    onMutate: () => setFailure(null),
    onError: (error) => setFailure(error.message),
    onSuccess: async (session) => {
      queryClient.setQueryData(sessionQuery.queryKey, session)
      await router.navigate({ to: "/" })
    },
  })

  return (
    <AuthFrame>
      <form
        noValidate
        className="flex flex-col gap-6"
        onSubmit={(event) => {
          event.preventDefault()
          const form = new FormData(event.currentTarget)
          signIn.mutate({ email: String(form.get("email") ?? ""), password: String(form.get("password") ?? "") })
        }}
      >
        <h1 className="type-title">Sign in</h1>

        {failure ? <FormError>{failure}</FormError> : null}

        <Field label="Email" name="email" type="email" inputMode="email" autoComplete="username" spellCheck={false} autoFocus />
        <PasswordField label="Password" name="password" autoComplete="current-password" />

        <div className="flex flex-wrap items-center gap-3">
          <Button type="submit" size="lg" disabled={signIn.isPending}>
            {signIn.isPending ? "Signing in" : "Sign in"}
          </Button>
          {sso?.enabled ? (
            // A full navigation, not a request: the browser has to go to the organisation's sign-in page.
            <Button asChild size="lg" variant="outline">
              <a href="/api/session/sso">Sign in with {sso.name}</a>
            </Button>
          ) : null}
        </div>
      </form>
    </AuthFrame>
  )
}
