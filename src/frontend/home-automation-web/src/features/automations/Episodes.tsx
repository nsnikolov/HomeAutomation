import { useQuery } from '@tanstack/react-query'
import {
  AutomationApiError, automationKeys, automationsApi, closeReasonLabels, effectLabels, operationLabels, reasonLabels, restoreLabels, snapshotLabels,
  type AutomationEpisode, type EpisodeEntry,
} from '../../shared/automations'
import { formatDateTime, formatWhen } from '../../shared/dates'
import type { Property } from '../../shared/types'
import { Badge, Card } from '../../shared/ui'
import { deviceLabel } from '../../shared/deviceLabels'

const open = (entry: EpisodeEntry) => entry.status === 'applied' || entry.status === 'restoring' || entry.status === 'retry'

function devices(entries: EpisodeEntry[]) {
  const off = [...new Set(entries.filter(entry => entry.operation === 'power' && entry.applied === 'off').map(entry => entry.deviceName))]
  const changed = [...new Set(entries.filter(entry => !(entry.operation === 'power' && entry.applied === 'off')).map(entry => entry.deviceName))]
    .filter(name => !off.includes(name))
  return { off, changed }
}

/** “Отпадане на мрежата от 22:14 · изключени: Бойлер, Печка · ще се върнат 5 мин след стабилна мрежа”, one line per open episode. */
export function EpisodeBanner({ property, episodes }: { property: Property; episodes: AutomationEpisode[] }) {
  if (episodes.length === 0) return null
  return <div className="automation-episodes">
    {episodes.map(episode => {
      const pending = episode.entries.filter(open)
      const { off, changed } = devices(pending)
      const parts = [`${episode.ruleName}${episode.mode === 'simulate' ? ' (симулация)' : ''} от ${formatWhen(episode.startedAt, property.timeZone)}`]
      if (off.length) parts.push(`${episode.mode === 'simulate' ? 'щяха да са изключени' : 'изключени'}: ${off.join(', ')}`)
      if (changed.length) parts.push(`${episode.mode === 'simulate' ? 'щяха да са променени' : 'променени'}: ${changed.join(', ')}`)
      const waiting = episode.endHoldSeconds > 0 ? `${Math.round(episode.endHoldSeconds / 60)} мин след ${episode.recoveryLabel ?? 'края'}` : 'след края'
      parts.push(episode.status === 'restoring'
        ? `връщане: остават ${new Set(pending.filter(entry => entry.restore !== 'none').map(entry => entry.deviceName)).size}`
        : `ще се върнат ${waiting}`)
      return <p key={episode.id} className="automation-episode-banner" role="status">{parts.join(' · ')}</p>
    })}
  </div>
}

function restoreText(entry: EpisodeEntry) {
  if (open(entry)) return snapshotLabels[entry.status]
  const value = entry.restoredValue ? ` → ${entry.restoredValue}` : ''
  const reason = entry.reason && entry.status !== 'restored' ? ` · ${reasonLabels[entry.reason] ?? entry.reason}` : ''
  return `${snapshotLabels[entry.status]}${value}${reason}`
}

/** Recent episodes as groups: start → actions → end → restore, and for every device before / applied / restored or why not. */
/** `devices` adds the provider and type to each name (“Бойлер · eWeLink реле”), so equal names stay apart. */
export function EpisodeHistory({ property, devices }: {
  property: Property; devices?: ReadonlyMap<number, { provider: string; kind: string }>
}) {
  const episodes = useQuery({ queryKey: [...automationKeys.all(property.id), 'episodes'], queryFn: ({ signal }) => automationsApi.episodes(property.id, signal),
    retry: false })
  if (episodes.isPending) return <p role="status">Зареждане на епизодите…</p>
  if (episodes.isError) return <p className="form-error">{episodes.error instanceof AutomationApiError ? episodes.error.message : 'Епизодите не могат да се заредят.'}</p>
  if (episodes.data.length === 0) return null
  return <section aria-label="Епизоди" className="automation-episode-history">
    <h2>Епизоди</h2>
    {episodes.data.map(episode => <Card key={episode.id} className="automation-episode" aria-label={`Епизод ${episode.ruleName}`}>
      <h3>{episode.ruleName} <Badge className={episode.status === 'closed' ? 'tone-neutral' : 'tone-info'}>
        {episode.status === 'active' ? 'Активен' : episode.status === 'restoring' ? 'Връщане' : 'Приключен'}</Badge>
        {episode.mode === 'simulate' && <Badge className="tone-neutral">Симулация</Badge>}</h3>
      <p className="muted">Начало {formatDateTime(episode.startedAt, property.timeZone)}
        {episode.endDetectedAt && <> → край {formatDateTime(episode.endDetectedAt, property.timeZone)}</>}
        {episode.closedAt && <> → върнато {formatDateTime(episode.closedAt, property.timeZone)}</>}
        {episode.interruptions > 0 && <> · връщането е прекъснато {episode.interruptions}×</>}
        {episode.closeReason && closeReasonLabels[episode.closeReason] && <> · {closeReasonLabels[episode.closeReason]}</>}</p>
      {episode.effectStatus && <p className={episode.effectStatus === 'failed' ? 'automation-warning' : 'muted'}>
        {effectLabels[episode.effectStatus]}{episode.effectStatus === 'pending' && episode.effectDueAt
          ? ` в ${formatWhen(episode.effectDueAt, property.timeZone)}` : ''}{episode.effectDetail ? `: ${episode.effectDetail}` : ''}
        {episode.loadWatts != null && <small> · мощност {Math.round(episode.loadWatts)} W</small>}</p>}
      {episode.entries.length === 0 ? <p className="muted">Нищо не беше променено.</p>
        : <div className="table-scroll"><table className="rules-table">
          <thead><tr><th>Устройство</th><th>Операция</th><th>Преди</th><th>Направено</th><th>При възстановяване</th><th>Връщане</th></tr></thead>
          <tbody>{episode.entries.map(entry => <tr key={`${entry.deviceId}:${entry.operation}`}>
            <td>{deviceLabel({ ...devices?.get(entry.deviceId), name: entry.deviceName })}{entry.stage > 0 && <small className="muted"> · стъпка {entry.stage}</small>}</td>
            <td>{operationLabels[entry.operation]}</td>
            <td>{entry.before ?? '—'}</td>
            <td>{entry.applied} <small className="muted">{formatWhen(entry.appliedAt, property.timeZone)}</small></td>
            <td>{restoreLabels[entry.restore]}{entry.restore === 'setSpecific' && entry.restoreValue ? `: ${entry.restoreValue}` : ''}</td>
            <td>{restoreText(entry)}</td>
          </tr>)}</tbody>
        </table></div>}
    </Card>)}
  </section>
}
