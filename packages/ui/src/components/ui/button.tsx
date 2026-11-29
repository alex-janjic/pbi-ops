import * as React from "react"
import { cva, type VariantProps } from "class-variance-authority"
import { Slot } from "radix-ui"
import { cn } from "../../lib/utils"

/*
 * Controls are square cells. The primary action is ink, like a filled cell;
 * `brand` is reserved for the one celebratory or landing call per view.
 *
 * Each size carries exactly one type role. Two `type-*` classes on one element
 * do not merge, so never put a type role in the base string.
 */
const buttonVariants = cva(
  "inline-flex shrink-0 items-center justify-center gap-2 rounded-none font-medium whitespace-nowrap transition-[background-color,color,border-color,transform] duration-(--dur-fast) ease-out select-none active:translate-y-px disabled:pointer-events-none disabled:opacity-45 aria-invalid:border-critical-solid [&_svg]:pointer-events-none [&_svg]:shrink-0 [&_svg:not([class*='size-'])]:size-4",
  {
    variants: {
      variant: {
        default: "bg-primary text-primary-foreground hover:bg-ink-soft",
        brand: "bg-brand text-brand-ink hover:bg-brand-deep",
        outline:
          "border border-ink bg-transparent text-ink hover:bg-ink hover:text-ink-inverse",
        secondary: "bg-secondary text-secondary-foreground hover:bg-mist-deep",
        ghost: "text-ink hover:bg-accent",
        destructive:
          "bg-destructive text-white hover:bg-destructive-deep dark:text-canvas",
        link: "h-auto px-0 text-blue underline hover:text-blue-deep",
      },
      size: {
        default: "h-9 px-4 type-ui",
        xs: "h-6 gap-1 px-2 type-label [&_svg:not([class*='size-'])]:size-3",
        sm: "h-8 gap-1.5 px-3 type-ui",
        lg: "h-12 px-7 type-body font-medium",
        icon: "size-9 type-ui",
        "icon-xs": "size-6 [&_svg:not([class*='size-'])]:size-3",
        "icon-sm": "size-8 type-ui",
        "icon-lg": "size-12 type-body",
      },
    },
    compoundVariants: [{ variant: "link", className: "h-auto px-0" }],
    defaultVariants: {
      variant: "default",
      size: "default",
    },
  }
)

function Button({
  className,
  variant = "default",
  size = "default",
  asChild = false,
  ...props
}: React.ComponentProps<"button"> &
  VariantProps<typeof buttonVariants> & {
    asChild?: boolean
  }) {
  const Comp = asChild ? Slot.Root : "button"

  return (
    <Comp
      data-slot="button"
      data-variant={variant}
      data-size={size}
      className={cn(buttonVariants({ variant, size, className }))}
      {...props}
    />
  )
}

export { Button, buttonVariants }
