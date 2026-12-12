import { useId, useState, type FormEvent } from 'react'
import { useQuery } from '@tanstack/react-query'
import { api, ApiError } from '../shared/api'
import { formatRelative } from '../shared/dates'
import type { DaikinLocalDevice, DaikinLocalSettings as Settings, Property } from '../shared/types'
import { Badge, Button, Card, Input } from '../shared/ui'

const stateLabels: Record<string, string> = {
  Waiting: 'Чака първо четене', Reachable: 'Достъпен', Unreachable: 'Недостъпен', NameMismatch: 'Друго име на уреда', Unbound: 'Не е свързан',
}
const maximumUnits = 16

/** A dotted-quad IPv4 literal in 10/8, 172.16/12 or 192.168/16, as the server requires. */
export function isPrivateAddress(host: string) {
  const parts = host.split('.')
  if (parts.length !== 4 || parts.some(part => !/^(0|[1-9]\d{0,2})$/.test(part) || Number(part) > 255)) return false
  const [a, b] = parts.map(Number)
  return a === 10 || (a === 172 && b >= 16 && b <= 31) || (a === 192 && b === 168)
}

/**
 * Local Daikin (LAN) settings of the property: on/off, interval and the units with their private addresses, chosen from the property's
 * Daikin air conditioners. Owner and Admin edit; a save applies without a restart. Hidden until the configuration vault schema exists.
 */
export function DaikinLocalSettings({ property }: { property: Property }) {
  const query = useQuery({
    queryKey: ['daikin-local', property.id],
    queryFn: ({ signal }) => api.daikinLocal(property.id, signal),
    retry: false,
  })
  if (query.isPending) return null
  if (query.isError) return query.error instanceof ApiError && (query.error.status === 404 || query.error.status === 503) ? null
    : <p className="notice" role="alert">Локалните настройки на Daikin не се заредиха.{' '}
      <Button variant="outline" onClick={() => void query.refetch()}>Опитай пак</Button></p>
  return <DaikinLocalForm key={`${query.data.revision}:${query.data.source}`} property={property.id} settings={query.data}
    refresh={async () => { await query.refetch() }} />
}

function DaikinLocalForm({ property, settings, refresh }: { property: number; settings: Settings; refresh: () => Promise<void> }) {
  const id = useId()
  const [enabled, setEnabled] = useState(settings.enabled)
  const [poll, setPoll] = useState(String(settings.pollSeconds))
  const [devices, setDevices] = useState<DaikinLocalDevice[]>(settings.devices.map(({ host, deviceId }) => ({ host, deviceId })))
  const [pending, setPending] = useState(false)
  const [result, setResult] = useState<{ ok: boolean; text: string }>()
  const { canEdit, candidates } = settings
  const names = new Map(candidates.map(candidate => [candidate.deviceId, candidate.name]))
  const unused = candidates.filter(candidate => !devices.some(device => device.deviceId === candidate.deviceId))
  const states = new Map(settings.devices.map(device => [`${device.deviceId}@${device.host}`, device]))

  function problems() {
    const list: string[] = []
    const seconds = Number(poll)
    if (!Number.isInteger(seconds) || seconds < settings.minimumPollSeconds || seconds > settings.maximumPollSeconds)
      list.push(`Интервалът трябва да е между ${settings.minimumPollSeconds} и ${settings.maximumPollSeconds} s.`)
    if (enabled && devices.length === 0) list.push('Добавете поне един уред, за да включите локалния източник.')
    if (devices.some(device => !isPrivateAddress(device.host.trim())))
      list.push('Всеки адрес трябва да е частен IPv4 адрес (10.x, 172.16–31.x или 192.168.x), например 192.168.0.110.')
    if (new Set(devices.map(device => device.host.trim())).size !== devices.length) list.push('Един адрес е посочен два пъти.')
    if (new Set(devices.map(device => device.deviceId)).size !== devices.length) list.push('Един уред е посочен два пъти.')
    return list
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    if (pending || !canEdit) return
    const invalid = problems()
    if (invalid.length > 0) {
      setResult({ ok: false, text: invalid.join(' ') })
      return
    }
    setPending(true)
    setResult(undefined)
    try {
      await api.saveDaikinLocal(property, { revision: settings.revision, enabled, pollSeconds: Number(poll),
        devices: devices.map(device => ({ host: device.host.trim(), deviceId: device.deviceId })) })
      setResult({ ok: true, text: 'Запазено. Важи веднага, без рестарт.' })
      await refresh()
    } catch (error) {
      const status = error instanceof ApiError ? error.status : 0
      if (status === 409) await refresh()
      setResult({ ok: false, text: status === 409 ? 'Настройките са променени междувременно. Прегледайте актуалните и запазете отново.'
        : status === 426 ? 'Отворете Settings през HTTPS, за да запазите.'
          : status === 403 ? 'Само Owner и Admin на имота променят тези настройки.'
            : status === 400 && error instanceof ApiError && error.detail ? `Настройките не са валидни: ${error.detail}`
              : 'Настройките не бяха запазени.' })
    } finally {
      setPending(false)
    }
  }

  return <Card className="daikin-local-settings" aria-labelledby={id}>
    <h2 id={id}>Daikin локално (LAN)</h2>
    <p className="muted">Само четене по локалната мрежа за климатиците с класическото API; ONECTA остава резервен източник. Адресите са
      обикновени настройки, не тайни.</p>
    {settings.disabledByInstallation && <p className="notice" role="note">
      В конфигурацията на инсталацията е зададено DaikinLocal:Enabled=false. Локалният източник е изключен, каквото и да е записано тук.
    </p>}
    {settings.source === 'configuration' && <p className="muted" role="note">
      Показани са настройките от конфигурацията на инсталацията (още не са импортирани). Записът ги прави профил на имота.
    </p>}
    {candidates.length === 0 && <p className="muted">В този имот няма климатик Daikin, към който да се върже локален адрес.</p>}
    <form aria-label="Daikin локално" onSubmit={submit} className="settings-form">
      <fieldset disabled={!canEdit || pending}>
        <label className="check">
          <input type="checkbox" role="switch" checked={enabled} onChange={event => setEnabled(event.target.checked)} />
          Локалното четене е включено
        </label>
        <label htmlFor={`${id}-poll`}>Интервал (секунди)</label>
        <Input id={`${id}-poll`} type="number" required min={settings.minimumPollSeconds} max={settings.maximumPollSeconds}
          value={poll} onChange={event => setPoll(event.target.value)} />
        {devices.length > 0 && <ul className="daikin-local-units" aria-label="Локални уреди">
          {devices.map((device, index) => {
            const known = states.get(`${device.deviceId}@${device.host}`)
            const seen = known?.lastSuccessAt ? formatRelative(known.lastSuccessAt) : null
            return <li key={index}>
              <label>Уред<select className="input select-input" value={device.deviceId}
                onChange={event => setDevices(devices.map((item, at) => at === index ? { ...item, deviceId: Number(event.target.value) } : item))}>
                {!names.has(device.deviceId) && <option value={device.deviceId}>Уред #{device.deviceId} (не е от този имот)</option>}
                {candidates.filter(candidate => candidate.deviceId === device.deviceId || unused.includes(candidate))
                  .map(candidate => <option key={candidate.deviceId} value={candidate.deviceId}>{candidate.name}</option>)}
              </select></label>
              <label>IP адрес<Input value={device.host} inputMode="decimal" placeholder="192.168.0.110" maxLength={15}
                onChange={event => setDevices(devices.map((item, at) => at === index ? { ...item, host: event.target.value } : item))} /></label>
              {known?.state && <Badge>{stateLabels[known.state] ?? known.state}{seen ? ` · ${seen}` : ''}</Badge>}
              {canEdit && <Button type="button" variant="outline" aria-label={`Премахни ${names.get(device.deviceId) ?? `уред #${device.deviceId}`}`}
                onClick={() => setDevices(devices.filter((_, at) => at !== index))}>Премахни</Button>}
            </li>
          })}
        </ul>}
        {canEdit && <div className="daikin-local-actions">
          <Button type="button" variant="outline" disabled={unused.length === 0 || devices.length >= maximumUnits}
            onClick={() => setDevices([...devices, { host: '', deviceId: unused[0].deviceId }])}>Добави уред</Button>
          <Button type="submit">{pending ? 'Запазване…' : 'Запази'}</Button>
        </div>}
      </fieldset>
    </form>
    {!canEdit && <p className="muted">Само Owner и Admin на имота (през HTTPS) променят тези настройки.</p>}
    {result && <p role={result.ok ? 'status' : 'alert'}>{result.text}</p>}
  </Card>
}
