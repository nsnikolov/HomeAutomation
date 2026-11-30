import { formatDateTime, formatRelative, formatWhen } from './dates'

/**
 * Freshness indicators shared by every page: a status dot (online and fresh / stale / offline) and a yellow “преди 2 ч” chip for a
 * value that is no longer current. Rule: a stale value is shown muted (`data-stale` on the value or its container, styled in
 * styles.css) and the chip beside it carries the full local time in its tooltip.
 */
export type StatusTone = 'ok' | 'stale' | 'offline'
export const statusLabels: Record<StatusTone, string> = { ok: 'Онлайн, пресни данни', stale: 'Остарели данни', offline: 'Офлайн' }

export function StatusDot({ tone, model, at, timeZone }: {
  tone: StatusTone; model?: string | null; at: string | null | undefined; timeZone: string
}) {
  const text = [statusLabels[tone], model || null, `Последни данни: ${formatWhen(at, timeZone)}`].filter(Boolean).join(' · ')
  return <span className="daikin-dot" data-tone={tone} role="img" aria-label={text} title={text} />
}

/** “преди 2 ч” beside a stale value; the tooltip gives the source and the full time in the property zone. Nothing without a valid time. */
export function FreshnessChip({ at, timeZone, now, source }: {
  at: string | null | undefined; timeZone: string; now?: number; source?: string | null
}) {
  const age = formatRelative(at, now)
  if (!at || !age) return null
  const title = [source, `Последни данни ${formatDateTime(at, timeZone)}`].filter(Boolean).join(' · ')
  return <span className="daikin-chip freshness-chip" data-tone="warn" title={title}>{age}</span>
}
