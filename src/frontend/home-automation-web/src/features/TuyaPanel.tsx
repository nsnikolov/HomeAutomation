import { useState, type ReactNode } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { ChartLine, Droplet, RefreshCw, Thermometer } from 'lucide-react'
import { api, ApiError } from '../shared/api'
import { ActionMenu } from '../shared/ActionMenu'
import type { Property, TuyaDevice, TuyaReading } from '../shared/types'
import { Button, Card } from '../shared/ui'
import { formatDateTime } from '../shared/dates'
import { AssignHere } from './AssignHere'
import { DeviceCardOrder, orderDevices, useDevicePreferences } from './DeviceCardOrder'
import { SensorHistory } from './SensorHistory'
import { BatteryLevelGlyph, TileIcon } from './TileIcon'
import { FreshnessChip, StatusDot } from '../shared/Freshness'
import { PageHeader, SyncLine } from '../shared/PageHeader'
import { useViewMode, ViewToggle } from '../shared/ViewToggle'
import { CardHead, Details, ReadingValue } from './cards/CardParts'
import { TuyaKindIcon } from './tuya/icons'
import {
  batteryLevel, batteryTone, hasValue, kindLabels, newest, reading, readingLabel, readingText, supportChip,
  tuyaKind, tuyaSummary, tuyaTone,
} from './tuya/model'

export const tuyaViewKey = 'homeautomation:tuya-view'
const assignTexts = { idle: 'Присвои тук', pending: 'Присвоява се…', error: 'Устройството не беше присвоено.' }

const statusText: Record<string, string> = {
  notConfigured: 'Tuya Cloud project credentials and a linked Smart Life account are required.',
  waitingForSchema: 'Apply the Tuya database migration to begin discovery.',
  waitingForSync: 'Waiting for the first Tuya synchronization.',
  syncing: 'Synchronizing with Tuya Cloud.',
  connected: 'Tuya Cloud synchronized.',
  partial: 'Some Tuya devices or specifications could not be read.',
  unavailableForProperty: 'This property has no assigned Tuya devices.',
  unavailable: 'Tuya Cloud is temporarily unavailable.',
  subscriptionExpired: 'The Tuya Cloud plan or API subscription has expired.',
  authenticationFailed: 'Tuya authentication failed. Check the project credentials and server clock.',
  accessDenied: 'Check the Tuya project region, API permissions, and linked account.',
  quotaExceeded: 'The Tuya Cloud usage quota is exhausted.',
  rateLimited: 'Tuya Cloud temporarily limited requests.',
  syncDeferred: 'The next discovery is scheduled later.',
}

type Visibility = { hidden: boolean; busy: boolean; toggle: () => void }

export function TuyaPanel({ property }: { property: Property }) {
  const preferences = useDevicePreferences(property.id, 'tuya')
  const [showHidden, setShowHidden] = useState(false)
  const [cardView, setCardView] = useViewMode(tuyaViewKey)
  const client = useQueryClient()
  const key = ['property', property.id, 'tuya']
  const query = useQuery({ queryKey: key, queryFn: ({ signal }) => api.tuya(property.id, signal), refetchInterval: 30_000 })
  const state = query.data
  const refresh = useMutation({
    mutationFn: () => api.refreshTuya(property.id),
    onSettled: () => client.invalidateQueries({ queryKey: key }),
  })
  const deferred = !!state?.nextSync && Date.parse(state.nextSync) > Date.now()
  const errorCode = refresh.error instanceof ApiError ? refresh.error.code : undefined
  const hidden = new Set(preferences.data.hidden)
  const isVisible = (device: TuyaDevice) => !hidden.has(device.id)
  const hiddenAssigned = orderDevices(state?.devices ?? [], preferences.data.order.assigned).filter(device => !isVisible(device))
  const hiddenUnassigned = orderDevices(state?.unassigned ?? [], preferences.data.order.unassigned).filter(device => !isVisible(device))
  const hiddenCount = hiddenAssigned.length + hiddenUnassigned.length
  const visibility = (device: TuyaDevice): Visibility | undefined => preferences.ready ? {
    hidden: hidden.has(device.id), busy: preferences.busy,
    toggle: () => preferences.update({ id: device.id, hidden: !hidden.has(device.id) }),
  } : undefined
  const detailed = cardView === 'detailed'
  const card = (device: TuyaDevice) =>
    <TuyaCard key={device.id} device={device} property={property} detailed={detailed} visibility={visibility(device)} />
  const row = (device: TuyaDevice, assignable: boolean) =>
    <TuyaRow key={device.id} device={device} property={property} assignable={assignable} detailed={detailed}
      visibility={visibility(device)} />
  const quiet = state?.status === 'connected' || state?.status === 'partial'
  const hasDevices = !!state && (state.devices.length > 0 || state.unassigned.length > 0)

  return <section aria-label="Smart Life / Tuya">
    <PageHeader title="Smart Life / Tuya"
      status={(!state || !quiet || query.isError) && <p role="status">{query.isError ? 'Tuya status could not be loaded.'
        : state ? statusText[state.status] ?? 'Tuya could not synchronize.' : 'Loading Tuya Cloud…'}</p>}
      summary={!!state?.devices.some(isVisible) && tuyaSummary(state.devices.filter(isVisible))}
      sync={state && state.status !== 'notConfigured' && state.status !== 'waitingForSchema' &&
        <SyncLine lastSuccess={state.lastSuccess} nextSync={deferred ? state.nextSync : null} timeZone={property.timeZone}
          partial={state.status === 'partial' ? statusText.partial : null}
          title={state.lastSuccess ? `Последна синхронизация ${formatDateTime(state.lastSuccess, property.timeZone)}` : undefined} />}
      view={hasDevices && <ViewToggle value={cardView} onChange={setCardView} />}
      actions={<>{state?.manage && <div className="filters tuya-toolbar">
        <Button variant="outline" onClick={() => refresh.mutate()} disabled={refresh.isPending || deferred}
          title={deferred && state.nextSync ? `Следващо откриване ${formatDateTime(state.nextSync, property.timeZone)}` : undefined}>
          <RefreshCw size={16} aria-hidden className={refresh.isPending ? 'daikin-spinner' : undefined} />Refresh discovery</Button>
        {state.providerCode !== null && <span className="daikin-chip" data-tone="alarm">Tuya error {state.providerCode}</span>}
        {refresh.isError && <p role="alert">{errorCode && statusText[errorCode] || 'Tuya discovery failed.'}</p>}
      </div>}
      {hiddenCount > 0 && <button type="button" className="text-link tuya-hidden-toggle" aria-expanded={showHidden}
        onClick={() => setShowHidden(value => !value)}>{showHidden ? 'Затвори скритите' : `Покажи скритите (${hiddenCount})`}</button>}</>} />
    {preferences.error && <p className="muted" role="alert">{preferences.error}</p>}
    {!preferences.loading && state?.devices.some(isVisible) && <section className="room"><h2>Assigned devices</h2>
      <DeviceCardOrder items={state.devices} group="assigned" preferences={preferences} visible={isVisible} className="daikin-grid">
        {card}</DeviceCardOrder>
    </section>}
    {!preferences.loading && state?.unassigned.some(isVisible) && <section className="room"><h2>Unassigned devices</h2>
      <DeviceCardOrder items={state.unassigned} group="unassigned" preferences={preferences} visible={isVisible} rows
        className="tuya-rows">{device => row(device, !!state.manage)}</DeviceCardOrder>
    </section>}
    {showHidden && hiddenCount > 0 && <section className="room"><h2>Hidden devices</h2>
      {!!hiddenAssigned.length && <div className="device-grid daikin-grid">{hiddenAssigned.map(card)}</div>}
      {!!hiddenUnassigned.length && <ul className="rows tuya-rows">{hiddenUnassigned.map(device =>
        <li key={device.id}><div className="ordered-row-content">{row(device, false)}</div></li>)}</ul>}
    </section>}
    {state?.manage && !hasDevices && <p>No Tuya devices have been discovered.</p>}
  </section>
}

function menu(device: TuyaDevice, visibility: Visibility | undefined) {
  return visibility && <ActionMenu label={`Действия за ${device.name}`} items={[
    { label: visibility.hidden ? 'Покажи отново' : 'Скрий', disabled: visibility.busy, onSelect: visibility.toggle },
  ]} />
}

/** Details rows: kind, model, snapshot time, specification and every reading with its Tuya code and report time. */
function detailRows(device: TuyaDevice, timeZone: string): [string, ReactNode][] {
  const chip = supportChip(device)
  const used = new Set<string>()
  return [
    ['Тип', kindLabels[tuyaKind(device)]],
    ['Модел', device.model || '—'],
    ['Облачна снимка', formatDateTime(device.receivedAt, timeZone)],
    ...(chip ? [['Спецификация', chip.title] as [string, ReactNode]] : []),
    ...device.readings.map(item => {
      let label = readingLabel(item.metric)
      if (used.has(label)) label = `${label} · ${item.code}`
      used.add(label)
      return [label, <ReadingDetail key={item.code} reading={item} timeZone={timeZone} />] as [string, ReactNode]
    }),
  ]
}

function ReadingDetail({ reading, timeZone }: { reading: TuyaReading; timeZone: string }) {
  return <>{readingText(reading)}<small className="muted"> · <code>{reading.code}</code> · {reading.reportedAt
    ? <time dateTime={reading.reportedAt}>{formatDateTime(reading.reportedAt, timeZone)}</time> : 'без час на отчитане'}
    {reading.quality === 'stale' && hasValue(reading) ? ' · последно известно' : ''}</small></>
}

/** A small battery icon with its fill and percentage; marked yellow below 20% and red at 10% or less. */
function Battery({ level, text, stale }: { level: number; text: string; stale?: boolean }) {
  const tone = batteryTone(level)
  return <span className={tone ? 'daikin-chip tuya-battery' : 'tuya-battery'} data-tone={tone} data-stale={stale || undefined}
    title={tone ? `Слаба батерия: ${text}` : `Батерия: ${text}`}>
    <BatteryLevelGlyph size={18} level={Math.min(1, Math.max(0, level / 100))} aria-hidden />
    <span className="sr-only">{tone ? 'Слаба батерия' : 'Батерия'}: </span>{text}
  </span>
}

function TuyaCard({ device, property, detailed, visibility }: {
  device: TuyaDevice; property: Property; detailed: boolean; visibility?: Visibility
}) {
  const [history, setHistory] = useState(false)
  const kind = tuyaKind(device)
  const offline = device.connectivity === 'offline'
  const temperature = reading(device, 'temperature')
  const humidity = reading(device, 'humidity')
  const battery = reading(device, 'batterySoc')
  const level = batteryLevel(device)
  const climate = [temperature, humidity].filter((item): item is TuyaReading => !!item)
  const staleClimate = climate.filter(item => item.quality === 'stale')
  const staleAt = staleClimate.map(item => item.reportedAt).filter((at): at is string => !!at).sort()[0]
  const others = device.readings.filter(item => hasValue(item) && !['temperature', 'humidity', 'batterySoc'].includes(item.metric))
  const chip = supportChip(device)
  const at = newest(device)

  return <Card className="device-card daikin-card ewelink-card tuya-card" data-offline={offline || undefined}>
    <CardHead icon={<TuyaKindIcon kind={kind} />} name={device.name}
      dot={<StatusDot tone={tuyaTone(device)} model={device.model} at={at} timeZone={property.timeZone} />}>
      {menu(device, visibility)}
    </CardHead>
    {offline && <p className="ewelink-offline">Офлайн · последни данни {formatDateTime(at, property.timeZone)}</p>}
    {chip && <span className="daikin-chip" title={chip.title}>{chip.label}</span>}
    {(climate.length > 0 || level !== null) && <div className="ewelink-values tuya-values" data-stale={staleClimate.length ? true : undefined}>
      {temperature && <ReadingValue big tile={<TileIcon model={{ icon: 'thermometer', tone: 'temperature' }} />}
        label="Температура" text={readingText(temperature)} />}
      {humidity && <ReadingValue big={!temperature} tile={<TileIcon model={{ icon: 'humidity', tone: 'humidity' }} />}
        label="Влажност" text={readingText(humidity)} />}
      {staleClimate.length > 0 && <FreshnessChip at={staleAt} timeZone={property.timeZone} />}
      {battery && level !== null && <Battery level={level} text={readingText(battery)} stale={battery.quality === 'stale'} />}
    </div>}
    {others.length > 0 && <p className="daikin-ambient">{others.map(item =>
      <span key={item.code} data-stale={item.quality === 'stale' || undefined}>{readingLabel(item.metric)}: {readingText(item)}</span>)}</p>}
    {climate.length > 0 && <button type="button" className="daikin-menu-trigger daikin-history-toggle" aria-expanded={history}
      onClick={() => setHistory(value => !value)}><ChartLine size={16} aria-hidden />История</button>}
    {history && <SensorHistory property={property} device={device.id} load={api.tuyaHistory} source="tuya" />}
    <Details open={detailed} rows={detailRows(device, property.timeZone)} />
  </Card>
}

/** One compact line for an unassigned device: icon, name, status, a short state chip, brief data when online, Присвои тук and ⋯. */
function TuyaRow({ device, property, assignable, detailed, visibility }: {
  device: TuyaDevice; property: Property; assignable: boolean; detailed: boolean; visibility?: Visibility
}) {
  const offline = device.connectivity === 'offline'
  const chip = supportChip(device)
  const at = newest(device)
  const temperature = reading(device, 'temperature')
  const humidity = reading(device, 'humidity')
  const battery = reading(device, 'batterySoc')
  const level = batteryLevel(device)
  const brief = device.connectivity === 'online' && (temperature || humidity || battery)
  return <div className="tuya-row" data-offline={offline || undefined}>
    <span className="daikin-device-icon tuya-row-icon" aria-hidden><TuyaKindIcon kind={tuyaKind(device)} size={18} /></span>
    <h3 className="tuya-row-name" title={device.name}>{device.name}</h3>
    <StatusDot tone={tuyaTone(device)} model={device.model} at={at} timeZone={property.timeZone} />
    <span className="tuya-row-state">
      {offline && <span className="daikin-chip" data-tone="alarm"
        title={`Устройството е офлайн · последни данни ${formatDateTime(at, property.timeZone)}`}>Офлайн</span>}
      {chip && <span className="daikin-chip" title={chip.title}>{chip.label}</span>}
      {brief && <span className="tuya-row-values" data-stale={tuyaTone(device) === 'stale' || undefined}>
        {temperature && <span title="Температура"><Thermometer size={15} aria-hidden /><span className="sr-only">Температура: </span>
          {readingText(temperature)}</span>}
        {humidity && <span title="Влажност"><Droplet size={15} aria-hidden /><span className="sr-only">Влажност: </span>
          {readingText(humidity)}</span>}
        {battery && level !== null && <Battery level={level} text={readingText(battery)} />}
      </span>}
    </span>
    <span className="tuya-row-end">
      {assignable && <AssignHere property={property.id} assign={() => api.assignTuya(property.id, device.id, null)}
        texts={assignTexts} className="tuya-assign" />}
      {menu(device, visibility)}
    </span>
    {detailed && <Details open rows={detailRows(device, property.timeZone)} />}
  </div>
}
