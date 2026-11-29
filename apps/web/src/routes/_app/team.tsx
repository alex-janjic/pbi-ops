import type { OperatorRole as AnyRole, ApprovalRule, Team, TeamMember } from "@pbi-ops/api-client"
import {
  Button,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { createFileRoute, useRouteContext } from "@tanstack/react-router"
import * as React from "react"
import { Field } from "@/auth/field"
import { FormError } from "@/auth/form-error"
import { PasswordField } from "@/auth/password-field"
import { when } from "@/fleet/health"
import { Screen, Sheet } from "@/fleet/screen"
import { api, queryClient, type Refusal, refusal, teamQuery } from "@/lib/api"

export const Route = createFileRoute("/_app/team")({
  head: () => ({ meta: [{ title: "Team · PBI-Ops" }] }),
  component: TeamScreen,
})

type OperatorRole = NonNullable<AnyRole>

const ROLES: { role: OperatorRole; can: string }[] = [
  { role: "Owner", can: "Everything, including who may sign in and what PBI-Ops is connected to." },
  { role: "Operator", can: "Runs the fleet: imports, rulings and plans. Cannot manage people or the connection." },
  { role: "Viewer", can: "Reads everything and changes nothing." },
]

const NOTHING: Refusal = { fields: {}, message: null }

function MemberRow({ member }: { member: TeamMember }) {
  const [problem, setProblem] = React.useState<string | null>(null)
  const done = async () => {
    setProblem(null)
    await queryClient.invalidateQueries({ queryKey: ["team"] })
  }

  const changeRole = useMutation({
    mutationFn: async (role: OperatorRole) => {
      const { error, response } = await api.PUT("/api/operators/{id}/role", { params: { path: { id: member.id } }, body: { role } })
      if (!response.ok) throw new Error(refusal(error, response.status).message ?? "The role was not changed.")
    },
    onSuccess: done,
    onError: (error) => setProblem(error.message),
  })
  const remove = useMutation({
    mutationFn: async () => {
      const { error, response } = await api.DELETE("/api/operators/{id}", { params: { path: { id: member.id } } })
      if (!response.ok) throw new Error(refusal(error, response.status).message ?? "They were not removed.")
    },
    onSuccess: done,
    onError: (error) => setProblem(error.message),
  })
  const busy = changeRole.isPending || remove.isPending

  return (
    <TableRow>
      <TableCell>
        <div className="flex flex-col">
          <span className="font-medium break-all text-ink">{member.email}</span>
          <span className="type-caption text-ink-muted">
            {member.isYou ? "You. " : ""}
            {member.hasPassword ? "Signs in with a password" : "Signs in through single sign-on only"}
          </span>
        </div>
      </TableCell>
      <TableCell>
        <Select value={member.role ?? undefined} disabled={busy} onValueChange={(role) => changeRole.mutate(role as OperatorRole)}>
          <SelectTrigger aria-label={`Role of ${member.email}`} className="w-36">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {ROLES.map((x) => (
              <SelectItem key={x.role} value={x.role}>
                {x.role}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
      </TableCell>
      <TableCell className="whitespace-nowrap type-ui text-ink-soft">{member.lastSignedInAt ? when(member.lastSignedInAt) : "Never"}</TableCell>
      <TableCell>
        <div className="flex flex-col items-end gap-1">
          {member.isYou ? null : (
            <Button variant="outline" size="xs" disabled={busy} aria-label={`Remove ${member.email}`} onClick={() => remove.mutate()}>
              Remove
            </Button>
          )}
          {problem ? (
            <span role="alert" className="max-w-[34ch] text-right type-caption whitespace-normal text-critical-fg">
              {problem}
            </span>
          ) : null}
        </div>
      </TableCell>
    </TableRow>
  )
}

function AddForm({ team }: { team: Team }) {
  const [email, setEmail] = React.useState("")
  const [role, setRole] = React.useState<OperatorRole>("Operator")
  const [password, setPassword] = React.useState("")
  const [refused, setRefused] = React.useState<Refusal>(NOTHING)

  const add = useMutation({
    mutationFn: async () => {
      const { error, response } = await api.POST("/api/operators", { body: { email, role, password: password || null } })
      return response.ok ? NOTHING : refusal(error, response.status)
    },
    onMutate: () => setRefused(NOTHING),
    onSuccess: async (result) => {
      setRefused(result)
      if (result !== NOTHING) return
      setEmail("")
      setPassword("")
      await queryClient.invalidateQueries({ queryKey: ["team"] })
    },
    onError: () => setRefused({ fields: {}, message: "The server did not answer. Nobody was added." }),
  })

  return (
    <form
      noValidate
      className="flex max-w-md flex-col gap-4"
      onSubmit={(event) => {
        event.preventDefault()
        add.mutate()
      }}
    >
      {refused.message ? <FormError>{refused.message}</FormError> : null}
      <Field
        label="Email"
        type="email"
        inputMode="email"
        autoComplete="off"
        spellCheck={false}
        value={email}
        onChange={(event) => setEmail(event.target.value)}
        error={refused.fields.email?.[0]}
      />
      <div className="flex flex-col gap-1.5">
        <label htmlFor="new-role" className="type-ui font-medium text-ink">
          Role
        </label>
        <Select value={role} onValueChange={(value) => setRole(value as OperatorRole)}>
          <SelectTrigger id="new-role" className="w-full">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {ROLES.map((x) => (
              <SelectItem key={x.role} value={x.role}>
                {x.role}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <p className="type-caption text-ink-muted">{ROLES.find((x) => x.role === role)?.can}</p>
      </div>
      <PasswordField
        label={team.ssoEnabled ? "First password (optional)" : "First password"}
        autoComplete="new-password"
        value={password}
        onChange={(event) => setPassword(event.target.value)}
        error={refused.fields.password?.[0]}
        hint={
          team.ssoEnabled
            ? `Leave it empty for someone who signs in with ${team.ssoName} only.`
            : "At least 12 characters. Give it to them yourself; they can change it once signed in."
        }
      />
      <Button type="submit" className="self-start" disabled={add.isPending}>
        Add this person
      </Button>
    </form>
  )
}

function PasswordForm() {
  const [current, setCurrent] = React.useState("")
  const [next, setNext] = React.useState("")
  const [refused, setRefused] = React.useState<Refusal>(NOTHING)
  const [changed, setChanged] = React.useState(false)

  const change = useMutation({
    mutationFn: async () => {
      const { error, response } = await api.PUT("/api/session/password", { body: { currentPassword: current, newPassword: next } })
      if (response.status === 429) return { fields: {}, message: "Too many attempts. Wait a minute, then try again." }
      return response.ok ? NOTHING : refusal(error, response.status)
    },
    onMutate: () => {
      setRefused(NOTHING)
      setChanged(false)
    },
    onSuccess: (result) => {
      setRefused(result)
      if (result !== NOTHING) return
      setCurrent("")
      setNext("")
      setChanged(true)
    },
    onError: () => setRefused({ fields: {}, message: "The server did not answer. The password was not changed." }),
  })

  return (
    <form
      noValidate
      className="flex max-w-md flex-col gap-4"
      onSubmit={(event) => {
        event.preventDefault()
        change.mutate()
      }}
    >
      {refused.message ? <FormError>{refused.message}</FormError> : null}
      <PasswordField
        label="Current password"
        autoComplete="current-password"
        value={current}
        onChange={(event) => setCurrent(event.target.value)}
        error={refused.fields.currentPassword?.[0]}
        hint="Leave it empty if you have none yet because you sign in through single sign-on."
      />
      <PasswordField
        label="New password"
        autoComplete="new-password"
        value={next}
        onChange={(event) => setNext(event.target.value)}
        error={refused.fields.newPassword?.[0]}
        hint="At least 12 characters."
      />
      <div className="flex flex-wrap items-center gap-4">
        <Button type="submit" variant="outline" disabled={change.isPending}>
          Change password
        </Button>
        {changed ? (
          <p role="status" className="type-ui text-healthy-fg">
            Password changed.
          </p>
        ) : null}
      </div>
    </form>
  )
}

const RULES: { rule: ApprovalRule; label: string; note: string }[] = [
  { rule: "Off", label: "No plan", note: "Whoever may change things applies a plan alone." },
  {
    rule: "RemovingPlans",
    label: "Plans that remove something",
    note: "A plan that deletes a workspace, a report or model, or a connection, or takes someone's access away.",
  },
  { rule: "EveryPlan", label: "Every plan", note: "Nothing is applied until a second person has approved it." },
]

/** Which plans someone other than their writer has to approve before they are applied. */
function ApprovalForm({ team }: { team: Team }) {
  const current = team.approval ?? "Off"
  const [rule, setRule] = React.useState<ApprovalRule>(current)
  const save = useMutation({
    mutationFn: async () => {
      const { response } = await api.PUT("/api/operators/approval", { body: { approval: rule } })
      if (!response.ok) throw new Error(`The server answered ${response.status}.`)
    },
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ["team"] }),
  })
  const alone = rule !== "Off" && (team.approvers ?? 0) < 2

  return (
    <form
      noValidate
      className="flex max-w-3xl flex-col gap-3"
      onSubmit={(event) => {
        event.preventDefault()
        save.mutate()
      }}
    >
      {save.isError ? <FormError>The server did not answer. Nothing was changed.</FormError> : null}
      <div role="radiogroup" aria-label="Which plans need a second person" className="divide-y divide-line border-y border-line">
        {RULES.map((option) => {
          const id = `approval-${option.rule}`
          return (
            <label key={option.rule} htmlFor={id} className="flex min-h-12 cursor-pointer items-center gap-3 py-2.5 hover:bg-mist-soft">
              <input
                id={id}
                type="radio"
                name="approval"
                className="ml-1 size-4 shrink-0 accent-ink"
                checked={rule === option.rule}
                onChange={() => setRule(option.rule)}
              />
              <span className="flex min-w-0 flex-col">
                <span className="type-ui font-medium text-ink">{option.label}</span>
                <span className="type-caption text-ink-muted">{option.note}</span>
              </span>
            </label>
          )
        })}
      </div>
      {alone ? (
        <p role="status" className="max-w-[66ch] type-ui text-attention-fg">
          Only one person here may change things, so such a plan could not be applied until someone else is added as an
          operator or owner.
        </p>
      ) : null}
      <p className="max-w-[66ch] type-caption text-ink-muted">
        The writer of a plan cannot approve it. A plan a pipeline writes with an API key is approved by a person.
      </p>
      <Button type="submit" variant="outline" className="self-start" disabled={save.isPending || rule === current}>
        Save
      </Button>
    </form>
  )
}

function TeamScreen() {
  const { operator } = useRouteContext({ from: "/_app" })
  const owner = operator.role === "Owner"
  const view = useQuery({ ...teamQuery, enabled: owner })
  const team = view.data

  return (
    <Screen
      title={owner ? "Team" : "Account"}
      lead={
        owner
          ? "Who may sign in to this installation, and what each of them may do. A change of role takes effect at once; removing someone ends their session."
          : `You are signed in as ${operator.email}, with the ${operator.role} role. An owner decides who may sign in and with which role.`
      }
      state={owner && view.isPending ? "loading" : owner && view.isError ? "error" : "ready"}
    >
      {owner && team ? (
        <>
          <section aria-labelledby="people" className="flex max-w-5xl flex-col gap-3">
            <h2 id="people" className="type-subtitle">
              People
            </h2>
            <Sheet>
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>Person</TableHead>
                    <TableHead>Role</TableHead>
                    <TableHead>Last signed in</TableHead>
                    <TableHead>
                      <span className="sr-only">Actions</span>
                    </TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {team.members.map((member) => (
                    <MemberRow key={member.id} member={member} />
                  ))}
                </TableBody>
              </Table>
            </Sheet>
            <dl className="flex max-w-3xl flex-col gap-1.5 type-ui">
              {ROLES.map((x) => (
                <div key={x.role} className="flex flex-wrap gap-x-3">
                  <dt className="w-20 font-medium text-ink">{x.role}</dt>
                  <dd className="min-w-0 flex-1 text-ink-soft">{x.can}</dd>
                </div>
              ))}
            </dl>
            {team.ssoEnabled ? (
              <p className="max-w-[66ch] type-ui text-ink-soft">
                {team.ssoName} is set up for signing in.{" "}
                {team.ssoAddsNewcomersAs
                  ? `Someone who signs in with it and is not listed here is added as ${team.ssoAddsNewcomersAs}.`
                  : "Only the people listed here get in with it."}
              </p>
            ) : null}
          </section>

          <section aria-labelledby="approval" className="flex flex-col gap-3">
            <div className="flex flex-col gap-1">
              <h2 id="approval" className="type-subtitle">
                A second person
              </h2>
              <p className="max-w-[66ch] type-ui text-ink-soft">Which plans someone other than their writer has to approve before they are applied.</p>
            </div>
            <ApprovalForm key={team.approval} team={team} />
          </section>

          <section aria-labelledby="add" className="flex flex-col gap-3">
            <h2 id="add" className="type-subtitle">
              Add someone
            </h2>
            <AddForm team={team} />
          </section>
        </>
      ) : null}

      <section aria-labelledby="password" className="flex flex-col gap-3">
        <h2 id="password" className="type-subtitle">
          Your password
        </h2>
        <PasswordForm />
      </section>
    </Screen>
  )
}
