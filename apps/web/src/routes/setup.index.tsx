import { Button } from "@pbi-ops/ui"
import { useMutation } from "@tanstack/react-query"
import { createFileRoute, Link, redirect, useRouter } from "@tanstack/react-router"
import * as React from "react"
import { AuthFrame } from "@/auth/auth-frame"
import { Field } from "@/auth/field"
import { FormError, SERVER_UNREACHABLE, TOO_MANY_ATTEMPTS } from "@/auth/form-error"
import { PasswordField } from "@/auth/password-field"
import { api, queryClient, sessionQuery } from "@/lib/api"

export const Route = createFileRoute("/setup/")({
  head: () => ({ meta: [{ title: "Set up · PBI-Ops" }] }),
  // Setup is open only while the installation has no owner.
  beforeLoad: async ({ context }) => {
    const session = await context.queryClient.ensureQueryData(sessionQuery)
    if (!session.setupRequired) throw redirect({ to: session.operator ? "/setup/connect" : "/sign-in" })
  },
  component: Setup,
})

type FieldErrors = Partial<Record<"setupCode" | "email" | "password", string>>

type Failure = { fields: FieldErrors } | { form: React.ReactNode }

function Setup() {
  const router = useRouter()
  const [failure, setFailure] = React.useState<Failure | null>(null)

  const createOwner = useMutation({
    mutationFn: async (body: { setupCode: string; email: string; password: string }) => {
      const result = await api.POST("/api/setup/owner", { body }).catch(() => null)
      if (!result) throw { form: SERVER_UNREACHABLE } satisfies Failure
      const { data, error, response } = result
      if (data) return data

      if (response.status === 400 && error && "errors" in error && error.errors) {
        const fields: FieldErrors = {}
        for (const [name, messages] of Object.entries(error.errors as Record<string, string[]>)) {
          fields[name as keyof FieldErrors] = messages[0]
        }
        throw { fields } satisfies Failure
      }
      if (response.status === 409) {
        throw {
          form: (
            <>
              This installation already has an owner.{" "}
              <Link to="/sign-in" className="underline underline-offset-4">
                Sign in instead
              </Link>
              .
            </>
          ),
        } satisfies Failure
      }
      if (response.status === 429) throw { form: TOO_MANY_ATTEMPTS } satisfies Failure
      throw { form: `The server answered ${response.status}. Try again.` } satisfies Failure
    },
    onMutate: () => setFailure(null),
    onError: (error) => setFailure(error as unknown as Failure),
    onSuccess: async (session) => {
      queryClient.setQueryData(sessionQuery.queryKey, session)
      await router.navigate({ to: "/setup/connect" })
    },
  })

  const fields = failure && "fields" in failure ? failure.fields : {}

  return (
    <AuthFrame step="Owner account">
      <form
        noValidate
        className="flex flex-col gap-6"
        onSubmit={(event) => {
          event.preventDefault()
          const form = new FormData(event.currentTarget)
          createOwner.mutate({
            setupCode: String(form.get("setupCode") ?? ""),
            email: String(form.get("email") ?? ""),
            password: String(form.get("password") ?? ""),
          })
        }}
      >
        <header className="flex flex-col gap-2">
          <h1 className="type-title">Create the owner account</h1>
          <p className="type-ui text-ink-soft">
            The owner runs this installation: they connect Power BI and decide what PBI-Ops may do.
          </p>
        </header>

        {failure && "form" in failure ? <FormError>{failure.form}</FormError> : null}

        <Field
          label="Setup code"
          name="setupCode"
          autoComplete="off"
          autoCapitalize="characters"
          autoCorrect="off"
          spellCheck={false}
          autoFocus
          placeholder="XXXX-XXXX"
          className="font-mono uppercase placeholder:normal-case"
          error={fields.setupCode}
          hint={
            <>
              Printed in the server log when PBI-Ops starts, on the line that says{" "}
              <span className="type-data whitespace-nowrap">Setup code</span>. It proves you run this server.
            </>
          }
        />
        <Field
          label="Email"
          name="email"
          type="email"
          inputMode="email"
          autoComplete="username"
          spellCheck={false}
          error={fields.email}
          hint="You sign in with this. PBI-Ops does not send email to it."
        />
        <PasswordField
          label="Password"
          name="password"
          autoComplete="new-password"
          error={fields.password}
          hint="At least 12 characters. A few words in a row work well."
        />

        <Button type="submit" size="lg" className="self-start" disabled={createOwner.isPending}>
          {createOwner.isPending ? "Creating the account" : "Create owner account"}
        </Button>
      </form>
    </AuthFrame>
  )
}
