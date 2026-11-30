import type { ReactNode } from 'react'
import { formatWhen } from './dates'

/**
 * The head of every page: title, optional description, status line, short summary and sync line, then one toolbar row for the
 * view toggle and actions. Pages pass their own texts, in the language they already use.
 */
export function PageHeader({ title, description, status, summary, sync, view, actions, children }: {
  title: ReactNode; description?: ReactNode; status?: ReactNode; summary?: ReactNode; sync?: ReactNode
  view?: ReactNode; actions?: ReactNode; children?: ReactNode
}) {
  return <>
    <div className="page-heading">
      <h1>{title}</h1>
      {description && <p>{description}</p>}
      {status}
      {summary && <p className="daikin-summary">{summary}</p>}
      {sync}
      {children}
    </div>
    {(view || actions) && <div className="daikin-toolbar page-toolbar">{view}{actions}</div>}
  </>
}

/** “Частични данни”: a yellow chip whose tooltip explains what could not be read. */
export function PartialChip({ title }: { title: string }) {
  return <span className="daikin-chip" data-tone="warn" title={title}>Частични данни</span>
}

/** “Синхронизирано 12:26 · следваща 12:56” and, for a partial result, the “Частични данни” chip. */
export function SyncLine({ lastSuccess, nextSync, timeZone, partial, title }: {
  lastSuccess: string | null | undefined; nextSync?: string | null; timeZone: string; partial?: string | null; title?: string
}) {
  return <p className="ewelink-sync" title={title}>
    Синхронизирано {formatWhen(lastSuccess, timeZone)}
    {nextSync && <> · следваща {formatWhen(nextSync, timeZone)}</>}
    {partial && <PartialChip title={partial} />}
  </p>
}
