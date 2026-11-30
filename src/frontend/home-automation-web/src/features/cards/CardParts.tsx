import type { ReactNode } from 'react'
import { Check, Eye, RotateCcw, X } from 'lucide-react'

/**
 * Building blocks of the compact provider device cards (Daikin ONECTA, eWeLink, Smart Life / Tuya). Page-wide parts (status dot,
 * freshness chip, view toggle, page header, sync line) live in src/shared.
 */

export function CardHead({ icon, name, dot, children }: { icon: ReactNode; name: string; dot: ReactNode; children?: ReactNode }) {
  return <header className="daikin-card-head">
    <span className="daikin-device-icon" aria-hidden>{icon}</span>
    <h2 className="daikin-name" title={name}>{name}</h2>
    {dot}
    <span className="daikin-head-end">{children}</span>
  </header>
}

/** A value with its decorative tone badge; the label is read out by screen readers and shown as a tooltip. */
export function ReadingValue({ tile, label, text, big }: { tile: ReactNode; label: string; text: string; big?: boolean }) {
  return <div className="daikin-reading" title={label}>{tile}<span className="sr-only">{label}: </span>
    <strong className={big ? 'daikin-big' : undefined}>{text}</strong></div>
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
