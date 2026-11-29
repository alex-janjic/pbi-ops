import type { Plan } from "@pbi-ops/api-client"
import {
  Button,
  Checkbox,
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { useNavigate } from "@tanstack/react-router"
import * as React from "react"
import { FormError } from "@/auth/form-error"
import { createPlan, releasesQuery } from "@/lib/api"

const LEAVE = "leave"

/**
 * Starts taking a rollout back. It only writes the plan: what goes back where, and who is left alone
 * and why, is read on the plan before anything happens.
 */
export function Rollback({ planId, rollback }: { planId: string; rollback: NonNullable<Plan["rollback"]> }) {
  const navigate = useNavigate()
  const [open, setOpen] = React.useState(false)
  const [fallback, setFallback] = React.useState(LEAVE)
  const [remove, setRemove] = React.useState(false)
  const [refused, setRefused] = React.useState<string | null>(null)
  const releases = useQuery({ ...releasesQuery(rollback.itemName, rollback.kind), enabled: open })
  const earlier = (releases.data?.releases ?? []).filter((x) => x.id !== rollback.releaseId)

  const write = useMutation({
    mutationFn: () =>
      createPlan({
        kind: "Rollback",
        onboard: null,
        customerId: null,
        rollback: { planId, fallbackReleaseId: fallback === LEAVE ? null : fallback, removeAdded: remove },
      }),
    onMutate: () => setRefused(null),
    onSuccess: (result) => {
      if ("errors" in result) setRefused(Object.values(result.errors)[0]?.[0] ?? "The plan could not be written.")
      else void navigate({ to: "/changes/$planId", params: { planId: result.plan.plan.id } })
    },
  })

  return (
    <section aria-labelledby="rollback" className="flex max-w-3xl flex-col gap-2">
      <h2 id="rollback" className="type-subtitle">
        Taking it back
      </h2>
      <p className="max-w-[66ch] type-ui text-ink-soft">
        {rollback.possible
          ? `This rollout published release ${rollback.version} to ${rollback.published.toLocaleString("en")} ${rollback.published === 1 ? "customer" : "customers"}. A rollback publishes again what each of them had before, as far as an earlier plan put it there.`
          : rollback.why}
      </p>
      {rollback.possible ? (
        <Dialog
          open={open}
          onOpenChange={(next) => {
            setOpen(next)
            if (!next) {
              setRefused(null)
              write.reset()
            }
          }}
        >
          <DialogTrigger asChild>
            <Button type="button" variant="outline" className="self-start">
              Plan a rollback
            </Button>
          </DialogTrigger>
          <DialogContent>
            <DialogHeader>
              <DialogTitle>Roll back release {rollback.version}</DialogTitle>
              <DialogDescription>
                This writes a plan you read first. PBI-Ops keeps no copy of what a rollout replaces, so going back
                means publishing an earlier release again.
              </DialogDescription>
            </DialogHeader>

            {refused || write.isError ? <FormError>{refused ?? "The server did not answer. Try again."}</FormError> : null}

            <div className="flex flex-col gap-1.5">
              <label htmlFor="rollback-fallback" className="type-ui font-medium text-ink">
                Where no plan published what was there before
              </label>
              <Select value={fallback} onValueChange={setFallback}>
                <SelectTrigger id="rollback-fallback" className="w-full">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value={LEAVE}>Leave the customer as it is</SelectItem>
                  {earlier.map((release) => (
                    <SelectItem key={release.id} value={release.id}>
                      Publish release {release.version}
                    </SelectItem>
                  ))}
                </SelectContent>
              </Select>
              <p className="type-caption text-ink-muted">
                A report that was published by hand before the rollout cannot be put back: there is no file of it.
              </p>
            </div>

            <div className="flex items-start gap-3">
              <Checkbox id="rollback-remove" className="mt-0.5" checked={remove} onCheckedChange={(on) => setRemove(on === true)} />
              <label htmlFor="rollback-remove" className="flex flex-col gap-0.5 type-ui text-ink">
                Remove the report where this rollout was the first to publish it
                <span className="type-caption text-ink-muted">Left in place otherwise. The plan lists every removal.</span>
              </label>
            </div>

            <DialogFooter>
              <Button type="button" disabled={write.isPending} onClick={() => write.mutate()}>
                Write the plan
              </Button>
            </DialogFooter>
          </DialogContent>
        </Dialog>
      ) : null}
    </section>
  )
}
