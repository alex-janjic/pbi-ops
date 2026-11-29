/*
 * `cn` is shadcn's class-merging package (it replaces clsx + tailwind-merge),
 * and it is what `npx shadcn add` imports. Re-exported here so the system's own
 * components and anything added by the CLI share one implementation.
 *
 * It runs unconfigured, which is why the type roles are `type-*` utilities and
 * not `text-*`: see styles/theme.css.
 */
export { cn } from "cn"
