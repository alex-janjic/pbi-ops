import {
  CircleCheckIcon,
  CircleDashedIcon,
  CircleHelpIcon,
  HandIcon,
  LockIcon,
  type LucideIcon,
  OctagonXIcon,
  PauseIcon,
  SkipForwardIcon,
  TriangleAlertIcon,
} from "lucide-react"

/*
 * Five tones carry every state in the product. A state always shows as
 * tone + icon + label; colour alone never carries meaning.
 */
export type Tone = "healthy" | "running" | "attention" | "critical" | "neutral"

export type FleetStatus =
  | "healthy"
  | "succeeded"
  | "running"
  | "warning"
  | "action"
  | "unhealthy"
  | "failed"
  | "blocked"
  | "paused"
  | "skipped"
  | "pending"
  | "unknown"

export interface StatusMeta {
  label: string
  tone: Tone
  icon: LucideIcon | null
  /** Unknown is drawn with a hatch instead of a colour. */
  hatched?: boolean
  /** What this state means, in the product's words. */
  meaning: string
}

export const STATUS: Record<FleetStatus, StatusMeta> = {
  healthy: { label: "Healthy", tone: "healthy", icon: CircleCheckIcon, meaning: "Observed state matches desired state and telemetry is fresh." },
  succeeded: { label: "Succeeded", tone: "healthy", icon: CircleCheckIcon, meaning: "The deployment was applied and verified." },
  running: { label: "Running", tone: "running", icon: null, meaning: "Work is in flight. Safe to leave; it survives a restart." },
  warning: { label: "Warning", tone: "attention", icon: TriangleAlertIcon, meaning: "Degraded, still serving. Look when you can." },
  action: { label: "Needs action", tone: "attention", icon: HandIcon, meaning: "Waiting on a person: an approval, a permission, a fixed setting." },
  unhealthy: { label: "Unhealthy", tone: "critical", icon: OctagonXIcon, meaning: "A report or refresh is broken for this customer." },
  failed: { label: "Failed", tone: "critical", icon: OctagonXIcon, meaning: "The operation stopped with an error and can be retried." },
  blocked: { label: "Blocked", tone: "neutral", icon: LockIcon, meaning: "Cannot start until a gate or dependency clears." },
  paused: { label: "Paused", tone: "neutral", icon: PauseIcon, meaning: "Stopped on purpose. Nothing new is scheduled." },
  skipped: { label: "Skipped", tone: "neutral", icon: SkipForwardIcon, meaning: "Left out of this rollout by a rule or a person." },
  pending: { label: "Pending", tone: "neutral", icon: CircleDashedIcon, meaning: "Targeted, not started yet." },
  unknown: { label: "Unknown", tone: "neutral", icon: CircleHelpIcon, hatched: true, meaning: "No fresh telemetry. Never shown as healthy." },
}

export const TONE_CLASSES: Record<Tone, { badge: string; solid: string; text: string }> = {
  healthy: { badge: "border-healthy-line bg-healthy-bg text-healthy-fg", solid: "bg-healthy-solid", text: "text-healthy-fg" },
  running: { badge: "border-running-line bg-running-bg text-running-fg", solid: "bg-running-solid", text: "text-running-fg" },
  attention: { badge: "border-attention-line bg-attention-bg text-attention-fg", solid: "bg-attention-solid", text: "text-attention-fg" },
  critical: { badge: "border-critical-line bg-critical-bg text-critical-fg", solid: "bg-critical-solid", text: "text-critical-fg" },
  neutral: { badge: "border-neutral-line bg-neutral-bg text-neutral-fg", solid: "bg-neutral-solid", text: "text-neutral-fg" },
}
