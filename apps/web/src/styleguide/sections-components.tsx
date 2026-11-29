import {
  Badge,
  Button,
  Checkbox,
  Dialog,
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  DialogTrigger,
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
  IdChip,
  Input,
  Label,
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
  Switch,
  Tabs,
  TabsContent,
  TabsList,
  TabsTrigger,
  toast,
  Tooltip,
  TooltipContent,
  TooltipTrigger,
} from "@pbi-ops/ui"
import { ArrowRightIcon, ChevronDownIcon, ExternalLinkIcon, PlusIcon, RefreshCwIcon, Trash2Icon } from "lucide-react"
import * as React from "react"
import { Ruled, RuledCell, Section } from "./section"

const CONFIRM_SLUG = "dune-freight"

function RetireDialog() {
  const [typed, setTyped] = React.useState("")
  const [open, setOpen] = React.useState(false)

  return (
    <Dialog
      open={open}
      onOpenChange={(next) => {
        setOpen(next)
        if (!next) setTyped("")
      }}
    >
      <DialogTrigger asChild>
        <Button variant="destructive">
          <Trash2Icon aria-hidden />
          Retire customer
        </Button>
      </DialogTrigger>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>Retire Dune Freight?</DialogTitle>
          <DialogDescription>
            Automation stops now. The workspace, 4 reports and 2 semantic models are kept for 30 days under the retention
            policy, then deleted. Deletion cannot be undone.
          </DialogDescription>
        </DialogHeader>
        <div className="flex flex-col gap-2">
          <Label htmlFor="confirm-slug">
            Type <code className="type-data">{CONFIRM_SLUG}</code> to confirm
          </Label>
          <Input
            id="confirm-slug"
            value={typed}
            onChange={(e) => setTyped(e.target.value)}
            autoComplete="off"
            spellCheck={false}
            className="font-mono"
          />
        </div>
        <DialogFooter>
          <DialogClose asChild>
            <Button variant="ghost">Keep customer</Button>
          </DialogClose>
          <Button
            variant="destructive"
            disabled={typed !== CONFIRM_SLUG}
            onClick={() => {
              setOpen(false)
              setTyped("")
              toast("Dune Freight is retiring", { description: "Resources are held until 20 December 2026." })
            }}
          >
            Retire customer
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

export function ComponentsSection() {
  return (
    <Section
      id="components"
      title={
        <>
          shadcn underneath. <strong className="font-semibold">Fleet on top.</strong>
        </>
      }
      lead="Every control is a standard shadcn component on Radix, restyled through tokens: square, flat, one focus ring. Add more with the shadcn CLI from packages/ui and they pick the system up."
    >
      <Ruled className="lg:grid-cols-2">
        <RuledCell label="Buttons">
          <div className="flex flex-wrap items-center gap-2">
            <Button>
              <PlusIcon aria-hidden />
              New customer
            </Button>
            <Button variant="outline">Preview changes</Button>
            <Button variant="secondary">Validate</Button>
            <Button variant="ghost">Cancel</Button>
            <Button variant="link">View audit trail</Button>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <Button variant="brand">
              Start rollout
              <ArrowRightIcon aria-hidden />
            </Button>
            <Button disabled>Deploying</Button>
            <Button size="sm">Retry</Button>
            <Button size="xs" variant="outline">
              Copy
            </Button>
            <Tooltip>
              <TooltipTrigger asChild>
                <Button size="icon" variant="outline" aria-label="Refresh now">
                  <RefreshCwIcon aria-hidden />
                </Button>
              </TooltipTrigger>
              <TooltipContent>Refresh now</TooltipContent>
            </Tooltip>
          </div>
          <p className="type-caption text-ink-muted">
            Ink is the primary action. Yellow is for the one action a view exists for, at most once per screen.
          </p>
        </RuledCell>

        <RuledCell label="Fields">
          <div className="grid gap-4 sm:grid-cols-2">
            <div className="flex flex-col gap-1.5">
              <Label htmlFor="sg-name">Display name</Label>
              <Input id="sg-name" defaultValue="Alder Logistics" />
            </div>
            <div className="flex flex-col gap-1.5">
              <Label htmlFor="sg-server">Database server</Label>
              <Input id="sg-server" aria-invalid aria-describedby="sg-server-error" defaultValue="sql-alder.internal" className="font-mono" />
              <p id="sg-server-error" className="type-caption text-critical-fg">
                Connection check failed: host not found. Check the server name, then validate again.
              </p>
            </div>
            <div className="flex flex-col gap-1.5">
              <Label htmlFor="sg-capacity">Capacity</Label>
              <Select defaultValue="f64-eu">
                <SelectTrigger id="sg-capacity" className="w-full">
                  <SelectValue />
                </SelectTrigger>
                <SelectContent>
                  <SelectItem value="f64-eu">F64, West Europe</SelectItem>
                  <SelectItem value="f64-us">F64, East US</SelectItem>
                  <SelectItem value="f8-dev">F8, development</SelectItem>
                </SelectContent>
              </Select>
            </div>
            <div className="flex flex-col gap-1.5">
              <Label htmlFor="sg-disabled">Workspace ID</Label>
              <Input id="sg-disabled" disabled defaultValue="Assigned after provisioning" />
            </div>
          </div>
          <div className="flex flex-wrap items-center gap-x-6 gap-y-3">
            <Label className="flex items-center gap-2">
              <Checkbox defaultChecked />
              Require a refresh check
            </Label>
            <Label className="flex items-center gap-2">
              <Switch defaultChecked />
              Pause before the final wave
            </Label>
          </div>
        </RuledCell>

        <RuledCell label="Tabs">
          <Tabs defaultValue="all">
            <TabsList>
              <TabsTrigger value="all">All</TabsTrigger>
              <TabsTrigger value="attention">Needs attention</TabsTrigger>
              <TabsTrigger value="outdated">Outdated</TabsTrigger>
            </TabsList>
            <TabsContent value="all" className="type-ui text-ink-soft">
              Cells switch the scope of one view.
            </TabsContent>
            <TabsContent value="attention" className="type-ui text-ink-soft">
              The selected cell fills with ink.
            </TabsContent>
            <TabsContent value="outdated" className="type-ui text-ink-soft">
              Three to five options; beyond that, use a select.
            </TabsContent>
          </Tabs>
          <Tabs defaultValue="inventory">
            <TabsList variant="line">
              <TabsTrigger value="inventory">Inventory</TabsTrigger>
              <TabsTrigger value="deployments">Deployments</TabsTrigger>
              <TabsTrigger value="drift">Drift</TabsTrigger>
              <TabsTrigger value="audit">Audit</TabsTrigger>
            </TabsList>
            <TabsContent value="inventory" className="type-ui text-ink-soft">
              Lines switch between the sections of a page.
            </TabsContent>
            <TabsContent value="deployments" className="type-ui text-ink-soft">
              Each section keeps its own URL.
            </TabsContent>
            <TabsContent value="drift" className="type-ui text-ink-soft">
              The underline is ink, never colour.
            </TabsContent>
            <TabsContent value="audit" className="type-ui text-ink-soft">
              Read-only for viewers.
            </TabsContent>
          </Tabs>
        </RuledCell>

        <RuledCell label="Tags and identifiers">
          <div className="flex flex-wrap items-center gap-1.5">
            <Badge>production</Badge>
            <Badge variant="secondary">eu</Badge>
            <Badge variant="outline">canary</Badge>
            <Badge variant="blue">Observe</Badge>
            <Badge variant="yellow">Deploy</Badge>
            <Badge variant="teal">Monitor</Badge>
            <Badge variant="coral">Repair</Badge>
          </div>
          <div className="flex flex-wrap items-center gap-2">
            <IdChip value="ws_8f3c2a71-4e0b" label="workspace ID" />
            <IdChip value="sha256:9b1de4c07a" label="package hash" />
          </div>
          <p className="type-caption text-ink-muted">
            Tags describe; they never show state. Anything an operator might paste elsewhere is a chip with a copy
            button.
          </p>
        </RuledCell>

        <RuledCell label="Menu">
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button variant="outline" className="self-start">
                Customer actions
                <ChevronDownIcon aria-hidden />
              </Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="start" className="w-60">
              <DropdownMenuLabel>Dune Freight</DropdownMenuLabel>
              <DropdownMenuItem>
                <RefreshCwIcon aria-hidden />
                Retry failed refresh
              </DropdownMenuItem>
              <DropdownMenuItem>Preview reconcile</DropdownMenuItem>
              <DropdownMenuItem>
                <ExternalLinkIcon aria-hidden />
                Open in Power BI
              </DropdownMenuItem>
              <DropdownMenuSeparator />
              <DropdownMenuItem variant="destructive">
                <Trash2Icon aria-hidden />
                Retire customer
              </DropdownMenuItem>
            </DropdownMenuContent>
          </DropdownMenu>
          <p className="type-caption text-ink-muted">Destructive items sit last, below a rule, and still open a confirmation.</p>
        </RuledCell>

        <RuledCell label="Destructive confirmation and toasts">
          <div className="flex flex-wrap items-center gap-2">
            <RetireDialog />
            <Button
              variant="outline"
              onClick={() =>
                toast.success("Refresh verified", { description: "Alder Logistics is on 1.2.0 and healthy." })
              }
            >
              Success toast
            </Button>
            <Button
              variant="outline"
              onClick={() =>
                toast.error("Refresh failed for Dune Freight", {
                  description: "The data source rejected the credentials. Update the secret reference, then retry.",
                  action: { label: "Retry", onClick: () => toast("Retry queued") },
                })
              }
            >
              Error toast
            </Button>
          </div>
          <p className="type-caption text-ink-muted">
            A destructive dialog says what is kept, what is deleted and when, then asks for the customer's slug. An
            error names the problem and the way out.
          </p>
        </RuledCell>
      </Ruled>
    </Section>
  )
}
