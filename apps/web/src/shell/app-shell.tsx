import {
  cn,
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuRadioGroup,
  DropdownMenuRadioItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
  Toaster,
  Wordmark,
} from "@pbi-ops/ui"
import { useMutation, useQuery } from "@tanstack/react-query"
import { Link, type LinkProps, useLocation, useRouteContext, useRouter } from "@tanstack/react-router"
import { ChevronsUpDownIcon, LogOutIcon, PlusIcon } from "lucide-react"
import type * as React from "react"
import { api, queryClient, selectTenant, sessionQuery, tenantsQuery } from "@/lib/api"
import { useTheme } from "@/lib/use-theme"
import { ReportIssue } from "./report-issue"
import { ServerStatus } from "./server-status"
import { ThemeSwitch } from "./theme-switch"

/*
 * The rail lists only screens that exist. A destination is added here in the
 * same change that adds its route, never before.
 */
const NAV: { to: LinkProps["to"]; label: string; exact?: boolean; also?: string }[] = [
  // A customer's page is a level below the fleet, so Fleet stays lit there.
  { to: "/", label: "Fleet", exact: true, also: "/customers/" },
  { to: "/findings", label: "Findings" },
  { to: "/changes", label: "Changes" },
  { to: "/catalog", label: "Catalog" },
  { to: "/connections", label: "Connections" },
  { to: "/refresh", label: "Refresh" },
  { to: "/access", label: "Access" },
  { to: "/usage", label: "Usage" },
  { to: "/subscriptions", label: "Subscriptions" },
  { to: "/alerts", label: "Alerts" },
  { to: "/imports", label: "Imports" },
  { to: "/receipt", label: "API receipt" },
  { to: "/audit", label: "Audit" },
  { to: "/team", label: "Team" },
  { to: "/integrations", label: "Integrations" },
  { to: "/system", label: "System" },
]

/** For an owner the Team screen is the team. For anyone else it holds only their own account, and is called that. */
function useNav() {
  const { operator } = useRouteContext({ from: "/_app" })
  return NAV.map((item) => (item.to === "/team" && operator.role !== "Owner" ? { ...item, label: "Account" } : item))
}

/** True on a page that sits below this destination without being it. */
function useIsBelow(also: string | undefined) {
  return useLocation({ select: (location) => also !== undefined && location.pathname.startsWith(also) })
}

function RailLink({ to, label, exact, also }: (typeof NAV)[number]) {
  const below = useIsBelow(also)

  return (
    <Link
      to={to}
      activeOptions={{ exact, includeSearch: false }}
      data-below={below || undefined}
      className="group flex h-9 items-center gap-2.5 px-2.5 type-ui text-rail-muted transition-colors duration-(--dur-fast) ease-out hover:bg-rail-hover hover:text-rail-fg focus-visible:outline-brand data-below:bg-rail-active data-below:font-medium data-below:text-rail-fg data-[status=active]:bg-rail-active data-[status=active]:font-medium data-[status=active]:text-rail-fg"
    >
      <span
        aria-hidden
        className="size-2 scale-0 bg-brand transition-transform duration-(--dur-base) ease-out group-data-below:scale-100 group-data-[status=active]:scale-100"
      />
      {label}
    </Link>
  )
}

/** The same destination in the bar that replaces the rail on a narrow screen. */
function BarLink({ to, label, exact, also }: (typeof NAV)[number]) {
  const below = useIsBelow(also)

  return (
    <Link
      to={to}
      activeOptions={{ exact, includeSearch: false }}
      data-below={below || undefined}
      className={cn(
        "flex h-8 items-center px-2.5 type-caption whitespace-nowrap text-rail-muted focus-visible:outline-brand",
        "data-below:bg-rail-active data-below:font-medium data-below:text-rail-fg",
        "data-[status=active]:bg-rail-active data-[status=active]:font-medium data-[status=active]:text-rail-fg"
      )}
    >
      {label}
    </Link>
  )
}

/**
 * Which tenant everything on screen belongs to, and the way to another. With one tenant it only names it; an owner can
 * add a further one from here.
 */
function TenantSwitcher({ compact = false }: { compact?: boolean }) {
  const { operator } = useRouteContext({ from: "/_app" })
  const router = useRouter()
  const tenants = useQuery(tenantsQuery)
  const switching = useMutation({ mutationFn: selectTenant })
  const current = tenants.data?.find((x) => x.current)
  const owner = operator.role === "Owner"
  if (!current || ((tenants.data?.length ?? 0) < 2 && !owner)) return null

  return (
    <DropdownMenu>
      <DropdownMenuTrigger
        aria-label={`Tenant: ${current.name}. Change tenant`}
        disabled={switching.isPending}
        className={cn(
          "flex min-w-0 items-center gap-2 text-left text-rail-fg transition-colors duration-(--dur-fast) ease-out hover:bg-rail-hover focus-visible:outline-brand",
          compact ? "h-8 max-w-36 px-2 type-caption" : "w-full border border-rail-line px-2.5 py-2"
        )}
      >
        <span className="flex min-w-0 flex-1 flex-col">
          {compact ? null : <span className="type-caption text-rail-muted">Tenant</span>}
          <span className="truncate type-ui font-medium">{current.name}</span>
        </span>
        <ChevronsUpDownIcon aria-hidden className="size-3.5 shrink-0 text-rail-muted" />
      </DropdownMenuTrigger>
      <DropdownMenuContent align="start" className="min-w-56">
        <DropdownMenuLabel>Tenants</DropdownMenuLabel>
        <DropdownMenuRadioGroup value={current.id} onValueChange={(id) => id !== current.id && switching.mutate(id)}>
          {tenants.data!.map((tenant) => (
            <DropdownMenuRadioItem key={tenant.id} value={tenant.id}>
              <span className="flex flex-col">
                <span>{tenant.name}</span>
                <span className="type-caption text-ink-muted">
                  {tenant.customers === 1 ? "1 customer" : `${tenant.customers.toLocaleString("en")} customers`}
                </span>
              </span>
            </DropdownMenuRadioItem>
          ))}
        </DropdownMenuRadioGroup>
        {owner ? (
          <>
            <DropdownMenuSeparator />
            <DropdownMenuItem onSelect={() => router.navigate({ to: "/setup/connect", search: { add: true } })}>
              <PlusIcon aria-hidden className="size-4" />
              Add a tenant
            </DropdownMenuItem>
          </>
        ) : null}
      </DropdownMenuContent>
    </DropdownMenu>
  )
}

/** Who is signed in, and the way out. */
function Account({ compact = false }: { compact?: boolean }) {
  const router = useRouter()
  const { operator } = useRouteContext({ from: "/_app" })

  const signOut = useMutation({
    mutationFn: () => api.DELETE("/api/session"),
    onSettled: async () => {
      queryClient.clear()
      await queryClient.resetQueries({ queryKey: sessionQuery.queryKey })
      await router.invalidate()
    },
  })

  return (
    <div className={cn("flex items-center gap-2", compact ? "justify-end" : "justify-between border-t border-rail-line pt-4")}>
      {compact ? null : (
        <p className="flex min-w-0 flex-col type-caption text-rail-fg" title={operator.email}>
          <span className="truncate">
            <span className="sr-only">Signed in as </span>
            {operator.email}
          </span>
          {operator.role === "Owner" ? null : <span className="text-rail-muted">{operator.role}</span>}
        </p>
      )}
      <button
        type="button"
        onClick={() => signOut.mutate()}
        disabled={signOut.isPending}
        className="flex h-8 shrink-0 items-center gap-1.5 px-2 type-caption font-medium text-rail-muted transition-colors duration-(--dur-fast) ease-out hover:bg-rail-hover hover:text-rail-fg focus-visible:outline-brand disabled:opacity-45"
      >
        <LogOutIcon aria-hidden className="size-3.5" />
        Sign out
      </button>
    </div>
  )
}

export function AppShell({ children }: { children: React.ReactNode }) {
  const [theme, setTheme] = useTheme()
  const nav = useNav()

  return (
    <>
      <a
        href="#main"
        className="sr-only focus:not-sr-only focus:fixed focus:top-3 focus:left-3 focus:z-50 focus:bg-brand focus:px-3 focus:py-2 focus:type-ui focus:font-medium focus:text-brand-ink"
      >
        Skip to content
      </a>

      <div className="lg:grid lg:min-h-svh lg:grid-cols-[15rem_minmax(0,1fr)]">
        <aside className="sticky top-0 z-40 hidden h-svh flex-col gap-8 bg-rail p-5 text-rail-fg lg:flex">
          <Link to="/" aria-label="PBI-Ops, fleet" className="self-start focus-visible:outline-brand">
            <Wordmark className="type-subtitle" />
          </Link>
          <TenantSwitcher />

          <nav aria-label="Main" className="-mx-1 min-h-0 flex-1 overflow-y-auto px-1">
            <ul className="flex flex-col gap-0.5">
              {nav.map((item) => (
                <li key={item.to}>
                  <RailLink {...item} />
                </li>
              ))}
            </ul>
          </nav>

          <div className="flex flex-col gap-4">
            <ServerStatus />
            <ThemeSwitch theme={theme} onChange={setTheme} />
            <ReportIssue />
            <Account />
          </div>
        </aside>

        {/* Below lg the rail folds into a bar. */}
        <header className="sticky top-0 z-40 bg-rail text-rail-fg lg:hidden">
          <div className="flex h-14 items-center justify-between gap-4 px-5">
            <Link to="/" aria-label="PBI-Ops, fleet" className="shrink-0 focus-visible:outline-brand">
              <Wordmark className="type-body whitespace-nowrap" />
            </Link>
            <div className="flex min-w-0 items-center gap-3">
              <TenantSwitcher compact />
              <ServerStatus compact />
              <ReportIssue compact />
              <Account compact />
            </div>
          </div>
          {NAV.length > 1 ? (
            <nav aria-label="Main" className="overflow-x-auto border-t border-rail-line">
              <ul className="flex w-max gap-1 px-3 py-1.5">
                {nav.map((item) => (
                  <li key={item.to}>
                    <BarLink {...item} />
                  </li>
                ))}
              </ul>
            </nav>
          ) : null}
        </header>

        <main id="main" className="min-w-0">
          {children}
        </main>
      </div>

      <Toaster theme={theme} position="bottom-right" />
    </>
  )
}
