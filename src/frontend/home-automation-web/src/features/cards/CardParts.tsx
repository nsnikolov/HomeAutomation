import { useState, type ReactNode } from 'react'
import { Check, Eye, RotateCcw, X } from 'lucide-react'
import { formatMoment } from '../../shared/utils'

/** Building blocks shared by the compact provider device cards (Daikin ONECTA, eWeLink, Smart Life / Tuya). */

export type CardView = 'compact' | 'detailed'
export type StatusTone = 'ok' | 'stale' | 'offline'
export const statusLabels: Record<StatusTone, string> = { ok: 'Онлайн, пресни данни', stale: 'Остарели данни', offline: 'Офлайн' }

/** The page-wide Компактно | Подробно choice, kept per page in localStorage; compact by default. */
export function useCardView(storageKey: string) {
  const [view, setView] = useState<CardView>(() => {
    try { return localStorage.getItem(storageKey) === 'detailed' ? 'detailed' : 'compact' } catch { return 'compact' }
  })
  function change(next: CardView) {
    setView(next)
    try { localStorage.setItem(storageKey, next) } catch { /* the choice still applies to this visit */ }
  }
  return [view, change] as const
}

export function CardViewToggle({ view, onChange }: { view: CardView; onChange: (view: CardView) => void }) {
  return <div className="monitor-view-toggle" role="group" aria-label="Изглед на картите">
    {([['compact', 'Компактно'], ['detailed', 'Подробно']] as const).map(([value, label]) =>
      <button key={value} type="button" aria-pressed={view === value} onClick={() => onChange(value)}>{label}</button>)}
  </div>
}

/** “HH:mm” in the property zone for today, otherwise “dd.MM HH:mm”. Never UTC. */
export function lastData(at: string | null | undefined, timeZone: string, now = new Date()) {
  const date = at ? new Date(at) : null
  if (!date || Number.isNaN(date.getTime())) return '—'
  const day = (value: Date) => new Intl.DateTimeFormat('en-CA', { timeZone, dateStyle: 'short' }).format(value)
  const time = new Intl.DateTimeFormat('bg-BG', { timeZone, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).format(date)
  return day(date) === day(now) ? time
    : `${new Intl.DateTimeFormat('bg-BG', { timeZone, day: '2-digit', month: '2-digit' }).format(date)} ${time}`
}

/** Short Bulgarian age such as “преди 4 ч” or “преди 12 мин”. */
export function ago(at: string | null | undefined, now = Date.now()) {
  const time = at ? Date.parse(at) : Number.NaN
  if (!Number.isFinite(time)) return null
  const minutes = Math.max(0, Math.floor((now - time) / 60000))
  if (minutes < 60) return `преди ${minutes} мин`
  const hours = Math.floor(minutes / 60)
  return hours < 48 ? `преди ${hours} ч` : `преди ${Math.floor(hours / 24)} дни`
}

export function StatusDot({ tone, model, at, timeZone }: { tone: StatusTone; model?: string | null; at: string | null | undefined; timeZone: string }) {
  const text = [statusLabels[tone], model || null, `Последни данни: ${lastData(at, timeZone)}`].filter(Boolean).join(' · ')
  return <span className="daikin-dot" data-tone={tone} role="img" aria-label={text} title={text} />
}

/** A yellow “преди 2 ч” chip beside a value that is no longer current; the full local time is in the tooltip. */
export function StaleChip({ at, timeZone }: { at: string | null | undefined; timeZone: string }) {
  const age = ago(at)
  if (!at || !age) return null
  return <span className="daikin-chip" data-tone="warn" title={`Последни данни ${formatMoment(at, timeZone)}`}>{age}</span>
}

/** “Синхронизирано 12:26 · следваща 12:56” and, for a partial result, a “Частични данни” chip explaining it in its tooltip. */
export function SyncLine({ lastSuccess, nextSync, timeZone, partial, title }: {
  lastSuccess: string | null | undefined; nextSync?: string | null; timeZone: string; partial?: string | null; title?: string
}) {
  return <p className="ewelink-sync" title={title}>
    Синхронизирано {lastData(lastSuccess, timeZone)}
    {nextSync && <> · следваща {lastData(nextSync, timeZone)}</>}
    {partial && <span className="daikin-chip" data-tone="warn" title={partial}>Частични данни</span>}
  </p>
}

/** A value with its decorative tone badge; the label is read out by screen readers and shown as a tooltip. */
export function ReadingValue({ tile, label, text, big }: { tile: ReactNode; label: string; text: string; big?: boolean }) {
  return <div className="daikin-reading" title={label}>{tile}<span className="sr-only">{label}: </span>
    <strong className={big ? 'daikin-big' : undefined}>{text}</strong></div>
}

export function CardHead({ icon, name, dot, children }: { icon: ReactNode; name: string; dot: ReactNode; children?: ReactNode }) {
  return <header className="daikin-card-head">
    <span className="daikin-device-icon" aria-hidden>{icon}</span>
    <h2 className="daikin-name" title={name}>{name}</h2>
    {dot}
    <span className="daikin-head-end">{children}</span>
  </header>
}

export function ReadOnlyChip() {
  return <span className="daikin-chip" data-tone="info"><Eye size={14} aria-hidden />Само наблюдение</span>
}

export function Details({ open, rows, children }: { open: boolean; rows: [string, ReactNode][]; children?: ReactNode }) {
  return <details className="daikin-details" open={open}>
    <summary>Детайли</summary>
    <dl className="device-readings">{rows.map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>
    {children}
  </details>
}

export type Feedback =
  | { kind: 'waiting' | 'uncertain'; text: string }
  | { kind: 'success' }
  | { kind: 'error'; text: string; detail: string; key: string; retry: () => void; retryDisabled: boolean }

/** Pending, brief success and error-with-retry under a control, the same on every provider card. */
export function ControlFeedback({ feedback, dismiss }: { feedback: Feedback | null; dismiss: (key: string) => void }) {
  if (!feedback) return null
  if (feedback.kind === 'success') return <p className="daikin-feedback" data-kind="success" role="status">
    <Check size={14} aria-hidden />Потвърдено</p>
  if (feedback.kind !== 'error') return <p className="daikin-feedback" data-kind={feedback.kind} role="status">{feedback.text}</p>
  return <div className="daikin-feedback" data-kind="error" role="alert" title={feedback.detail}>
    <span>{feedback.text}</span>
    <button type="button" className="daikin-retry" disabled={feedback.retryDisabled} onClick={feedback.retry}>
      <RotateCcw size={14} aria-hidden />Опитай пак</button>
    <button type="button" className="daikin-dismiss" aria-label="Скрий съобщението" onClick={() => dismiss(feedback.key)}>
      <X size={14} aria-hidden /></button>
  </div>
}
