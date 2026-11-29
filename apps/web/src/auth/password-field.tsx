import { Button } from "@pbi-ops/ui"
import { EyeIcon, EyeOffIcon } from "lucide-react"
import * as React from "react"
import { Field } from "./field"

type PasswordFieldProps = Omit<React.ComponentProps<typeof Field>, "type" | "trailing">

/** A password input the operator can reveal, so a long password can be checked before submitting. */
export function PasswordField(props: PasswordFieldProps) {
  const [shown, setShown] = React.useState(false)

  return (
    <Field
      {...props}
      type={shown ? "text" : "password"}
      className="pr-10"
      trailing={
        <Button
          type="button"
          variant="ghost"
          size="icon-sm"
          aria-label={shown ? "Hide password" : "Show password"}
          aria-pressed={shown}
          onClick={() => setShown((v) => !v)}
        >
          {shown ? <EyeOffIcon aria-hidden /> : <EyeIcon aria-hidden />}
        </Button>
      }
    />
  )
}
