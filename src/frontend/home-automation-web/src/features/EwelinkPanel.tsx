import { memo, useEffect, useRef, useState, type ReactNode } from 'react'
import { useDeviceAutomation } from './automations/DeviceAutomation'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useSearchParams } from 'react-router'
import { Droplet, Lock, Power, RefreshCw, ShieldCheck } from 'lucide-react'
import { api, ApiError } from '../shared/api'
import { ActionMenu, type ActionMenuItem } from '../shared/ActionMenu'
import { ConfirmDialog } from '../shared/ConfirmDialog'
import type { EwelinkDevice, Metric, Property, Reading } from '../shared/types'
import { Button, Card } from '../shared/ui'
import { formatDateTime } from '../shared/dates'
import { AssignHere } from './AssignHere'
import { DeviceCardOrder, useDevicePreferences } from './DeviceCardOrder'
import { formatReading } from './Devices'
import { CurrentGlyph, TileIcon, VoltageGlyph } from './TileIcon'
import { formatRelative } from '../shared/dates'
import { FreshnessChip, OfflineChip, StatusDot, type StatusTone } from '../shared/Freshness'
import { PageHeader, SyncLine } from '../shared/PageHeader'
import { useToast } from '../shared/Toast'
import { useViewMode, ViewToggle } from '../shared/ViewToggle'
import { CardHead, ControlFeedback, Details, ReadingValue, ReadOnlyChip, type Feedback } from './cards/CardParts'
import { Spinner } from './daikin/icons'
import { DeviceKindIcon } from './ewelink/icons'
import { useEnergyHistoryProbe } from './ewelink/EnergyHistoryProbe'
import { TodayEnergy } from './ewelink/TodayEnergy'
import { useEwelinkElectricalViewer } from './useEwelinkElectricalViewer'

export const ewelinkViewKey = 'homeautomation:ewelink-view'
const successMs = 4000

const electricalStatuses = {
  waitingForActivation: 'Изчаква активиране на отчитането на мощност.',
  awaitingReport: 'Отчитането е прието; чака промяна на измерването.',
  receivingReports: 'Получава живи отчети за мощност.',
  activationRejected: 'CoolKit отказа отчитането на мощност.',
  activationUnconfirmed: 'CoolKit не потвърди отчитането на мощност. Нов опит след малко.',
  scheduledCollection: 'Фоновото събиране е включено; следващият прозорец е насрочен.',
  deviceUnavailable: 'Устройството не отговори за отчитане на мощност. Нов опит по-късно.',
}

const controlLabels: Record<string, string> = {
  enabled: 'Разрешено', deviceDisabled: 'Изключено за това устройство', globalDisabled: 'Изключено в конфигурацията на backend-а',
  awaitingDiscovery: 'Изчаква проверка на протокола при следващото откриване', unsupported: 'Не поддържа ръчно управление',
}

const relayErrors: Record<string, string> = {
  relayConfirmationRequired: 'Командата изисква потвърждение.',
  commandPending: 'Предишна команда още се изпълнява.',
  relayUnavailable: 'Релето не е достъпно с прясно състояние.',
  relayAlreadyInState: 'Релето вече е в това състояние.',
  forbidden: 'Управлението е изключено или нямаш права.',
  unsupportedCommand: 'Устройството не поддържа тази команда.',
}

const statuses: Record<string, string> = {
  notConfigured: 'eWeLink Cloud needs approved Developer credentials.',
  waitingForSchema: 'Apply the eWeLink database migration to connect.',
  disconnected: 'No eWeLink account is connected.',
  connected: 'eWeLink account connected.',
  syncing: 'Synchronizing with eWeLink.',
  partial: 'eWeLink returned a partial inventory.',
  unavailableForProperty: 'This property has no assigned eWeLink devices.',
  reauthorizationRequired: 'Reconnect to restore eWeLink access.',
  accessDenied: 'The Developer app may lack permission to read eWeLink devices.',
  accessOrQuotaLimited: 'eWeLink denied access or reached its request quota.',
  quotaExceeded: 'The eWeLink quota is exhausted.',
  rateLimited: 'eWeLink temporarily limited requests.',
  syncDeferred: 'The next discovery is scheduled later.',
  unavailable: 'eWeLink is temporarily unavailable.',
  httpsRequired: 'Open Home Automation from the HTTPS origin registered with eWeLink.',
}

const relayState = (device: EwelinkDevice) => device.observedRelay ?? device.relay

/** “X онлайн · Y офлайн · Z включени” over the assigned devices. */
export function ewelinkSummary(devices: readonly EwelinkDevice[]) {
  const online = devices.filter(device => device.connectivity === 'online').length
  const offline = devices.filter(device => device.connectivity === 'offline').length
  const on = devices.filter(device => relayState(device) === true).length
  return `${online} онлайн · ${offline} офлайн · ${on} включени`
}

export function EwelinkPanel({ property }: { property: Property }) {
  const preferences = useDevicePreferences(property.id, 'ewelink')
  const cache = useQueryClient()
  const [params] = useSearchParams()
  const key = ['property', property.id, 'ewelink']
  const query = useQuery({ queryKey: key, queryFn: ({ signal }) => api.ewelink(property.id, signal), refetchInterval: 30_000 })
  const view = query.data
  const trace = params.get('ewelinkDiagnostics') === '1'
  useEffect(() => {
    if (!trace || !view) return
    let electricalRows = 0
    let liveRows = 0
    let waitingDevices = 0
    for (const device of view.devices) {
      if (device.electricalReporting?.status === 'awaitingReport') waitingDevices++
      for (const reading of device.measurements ?? []) {
        if (reading.metric !== 'activePower' && reading.metric !== 'voltage' && reading.metric !== 'current') continue
        electricalRows++
        if (reading.quality === 'fresh' && device.socketMetrics?.includes(reading.metric)) liveRows++
      }
    }
    console.info('eWeLink React trace', { cards: view.devices.length, electricalRows, liveRows, waitingDevices })
  }, [trace, view])
  useEwelinkElectricalViewer(property.id, view?.canViewLiveElectrical === true)
  const action = useMutation({
    mutationFn: async (operation: 'connect' | 'disconnect' | 'refresh') => {
      if (operation === 'connect') window.location.assign((await api.connectEwelink(property.id)).authorizationUrl)
      else await api.updateEwelink(property.id, operation)
    },
    onSettled: () => cache.invalidateQueries({ queryKey: key }),
  })
  const [cardView, setCardView] = useViewMode(ewelinkViewKey)
  const [confirmDisconnect, setConfirmDisconnect] = useState(false)
  const connected = view?.status !== 'disconnected'
  const errorCode = action.error instanceof ApiError ? action.error.code : undefined
  const toast = useToast()
  function refresh() {
    action.mutate('refresh', {
      onSuccess: () => toast.show('Refresh succeeded.'),
      onError: error => {
        const code = error instanceof ApiError ? error.code : undefined
        const text = code === 'syncDeferred' ? 'Refresh deferred.'
          : error instanceof ApiError && error.status === 429 ? 'Refresh rate-limited.' : 'Refresh failed.'
        toast.show([text, code && statuses[code]].filter(Boolean).join(' '), code === 'syncDeferred' ? 'info' : 'error')
      },
    })
  }
  const quietStatus = view?.status === 'connected' || view?.status === 'partial'
  return <section aria-label="eWeLink Cloud">
    <PageHeader title="eWeLink Cloud"
      status={(!view || !quietStatus || query.isError) && <p role="status">{query.isError ? 'eWeLink status could not be loaded.'
        : view ? statuses[view.status] ?? 'eWeLink could not synchronize.' : 'Loading eWeLink…'}</p>}
      summary={!!view?.devices.length && ewelinkSummary(view.devices)}
      sync={view && connected && <SyncLine lastSuccess={view.lastSuccess} nextSync={view.nextSync} timeZone={property.timeZone}
        partial={view.status === 'partial' ? statuses.partial : null}
        title={view.lastAttempt ? `Последен опит ${formatDateTime(view.lastAttempt, property.timeZone)}` : undefined} />}
      view={!!view?.devices.length && <ViewToggle value={cardView} onChange={setCardView} />}
      actions={view?.manage && <div className="filters">
        {(!connected || view.status === 'reauthorizationRequired') &&
          <Button onClick={() => action.mutate('connect')} disabled={action.isPending}>
            {connected ? 'Reconnect account' : 'Connect account'}
          </Button>}
        {connected && <>
          <Button variant="outline" onClick={refresh}
            disabled={action.isPending || view.status === 'reauthorizationRequired'}>
            <RefreshCw size={16} aria-hidden className={action.isPending && action.variables === 'refresh' ? 'daikin-spinner' : undefined} />
            Force Refresh</Button>
          <ActionMenu label="eWeLink account actions" items={[
            { label: 'Disconnect account…', destructive: true, disabled: action.isPending, onSelect: () => setConfirmDisconnect(true) },
          ]} />
        </>}
        {action.isError && action.variables !== 'refresh' &&
          <p role="alert">{errorCode && statuses[errorCode] || 'eWeLink account action failed.'}</p>}
      </div>}>
      {params.get('connect') === 'failed' && <p role="alert">eWeLink could not complete the connection or initial discovery.</p>}
      {params.get('connect') === 'success' && <p>eWeLink authorization completed.</p>}
    </PageHeader>
    {toast.element}
    <ConfirmDialog open={confirmDisconnect} title="Disconnect the eWeLink account?" confirmLabel="Disconnect account" destructive
      onCancel={() => setConfirmDisconnect(false)}
      onConfirm={async () => { await action.mutateAsync('disconnect'); setConfirmDisconnect(false) }}
      errorText={() => 'The eWeLink account could not be disconnected. Check the connection status and try again.'}>
      <ul>
        <li>Synchronization, electrical reporting and manual relay controls for every eWeLink device stop.</li>
        <li>The stored eWeLink authorization is removed. Reconnecting requires signing in to eWeLink again.</li>
        <li>Devices, room assignments, history and device settings are kept.</li>
      </ul>
    </ConfirmDialog>
    {preferences.error && <p className="muted" role="alert">{preferences.error}</p>}
    {!!view?.devices.length && <section className="room"><h2>Assigned devices</h2>
      <DeviceCardOrder items={view.devices} group="assigned" preferences={preferences} className="daikin-grid">{device =>
        <EwelinkCard device={device} property={property} assignable={false} manage={!!view.manage}
          detailed={cardView === 'detailed'} canConfigure={!!view.canConfigureConfirmation} />}</DeviceCardOrder>
    </section>}
    {!!view?.unassigned.length && <section className="room"><h2>Unassigned devices</h2>
      <DeviceCardOrder items={view.unassigned} group="unassigned" preferences={preferences} className="daikin-grid">{device =>
        <EwelinkCard device={device} property={property} assignable={!!view.manage} manage={false}
          detailed={cardView === 'detailed'} canConfigure={false} />}</DeviceCardOrder>
    </section>}
    {view?.manage && connected && !view.devices.length && !view.unassigned.length && <p>No eWeLink devices have been discovered.</p>}
  </section>
}

function tone(device: EwelinkDevice): StatusTone {
  if (device.connectivity === 'offline') return 'offline'
  return device.connectivity === 'online' && device.quality === 'fresh' ? 'ok' : 'stale'
}

function find(device: EwelinkDevice, metric: Metric): Reading | undefined {
  const reading = device.measurements?.find(item => item.metric === metric)
  return reading && reading.quality !== 'missing' && reading.number !== null ? reading : undefined
}

const shown = (reading: Reading) => formatReading({ ...reading, quality: 'fresh' })

/** A reading the card should not present as current: stale by the app's threshold, or a cloud snapshot of an electrical value. */
function lastKnown(device: EwelinkDevice, reading: Reading) {
  const electrical = reading.metric === 'activePower' || reading.metric === 'voltage' || reading.metric === 'current'
  return reading.quality !== 'fresh' || !!device.electricalReporting && electrical && !device.socketMetrics?.includes(reading.metric)
}

const EwelinkCard = memo(function EwelinkCard({ device, property, assignable, manage, detailed, canConfigure }: {
  device: EwelinkDevice; property: Property; assignable: boolean; manage: boolean; detailed: boolean; canConfigure: boolean
}) {
  const client = useQueryClient()
  const invalidate = () => client.invalidateQueries({ queryKey: ['property', property.id, 'ewelink'] })
  const command = useMutation({
    mutationFn: ({ on, confirmed }: { on: boolean; confirmed: boolean }) =>
      api.commandEwelinkRelay(property.id, device.id, on, confirmed),
    onSettled: invalidate,
  })
  const preference = useMutation({
    mutationFn: (enabled: boolean) => api.setEwelinkRelayWrites(property.id, device.id, enabled),
    onSettled: invalidate,
  })
  const confirmation = useMutation({
    mutationFn: (required: boolean) => api.setDeviceConfirmation(property.id, device.deviceId!, required),
    onSettled: invalidate,
  })
  const [asking, setAsking] = useState<boolean | null>(null)
  const [askNoConfirmation, setAskNoConfirmation] = useState(false)
  const automation = useDeviceAutomation(property.id, 'ewelink', device.id, device.name)
  const probe = useEnergyHistoryProbe(property.id, device, property.timeZone)
  const [dismissed, setDismissed] = useState<string | null>(null)
  const result = command.data && command.data.id !== device.relayCommand?.id ? command.data : device.relayCommand
  const own = !!result && result.id === command.data?.id
  const flash = useOwnConfirmation(own && result?.status === 'confirmed' ? result.id : null)

  const controlStatus = device.relayControlStatus
  const relay = relayState(device)
  const relayBlocked = result?.open || device.relayCommand?.open
    ? 'Изчаква следващата синхронизация да потвърди предишната команда.'
    : device.relayQuality !== 'fresh' || device.relay === null ? 'Състоянието на релето не е прясно.'
      : device.observedRelay != null && device.observedRelay !== device.relay
        ? 'Изчаква синхронизацията да съгласува състоянието на релето.' : null
  const writesOff = controlStatus === 'deviceDisabled' || controlStatus === 'globalDisabled'
  const locked = !manage ? 'Само операторът на акаунта eWeLink може да управлява.'
    : writesOff ? 'Управлението е изключено'
      : controlStatus === 'awaitingDiscovery' ? controlLabels.awaitingDiscovery
        : device.connectivity === 'offline' ? 'Устройството е офлайн'
          : relayBlocked
  const busy = command.isPending || !!result?.open
  const offline = device.connectivity === 'offline'

  function setRelay(on: boolean) {
    if (device.requiresRelayConfirmation) setAsking(on)
    else command.mutate({ on, confirmed: false })
  }

  const power = find(device, 'activePower')
  const voltage = find(device, 'voltage')
  const current = find(device, 'current')
  const temperature = find(device, 'temperature')
  const humidity = find(device, 'humidity')
  const primary = power ?? temperature ?? humidity
  const stale = !!primary && lastKnown(device, primary)
  const newest = [...(device.measurements ?? []).map(item => item.observedAt), device.observedRelayAt, device.relayAt]
    .filter((at): at is string => !!at).sort().at(-1) ?? device.seenAt

  const code = command.error instanceof ApiError ? command.error.code : undefined
  const feedback: Feedback | null = command.isPending ? null
    : command.isError && dismissed !== `request:${command.submittedAt}` ? {
      kind: 'error', key: `request:${command.submittedAt}`, retryDisabled: !!locked,
      text: code && Object.hasOwn(relayErrors, code) ? relayErrors[code] : 'Командата не беше изпратена. Провери състоянието и опитай пак.',
      detail: [command.variables?.on ? 'ON' : 'OFF', code, command.error instanceof Error ? command.error.message : null].filter(Boolean).join(' · '),
      retry: () => setRelay(command.variables!.on) }
    : result?.open ? { kind: 'waiting', text: 'Изпратено · чака потвърждение от следващата синхронизация.' }
      : own && result?.status === 'failed' && dismissed !== result.id ? {
        kind: 'error', key: result.id, retryDisabled: !!locked, text: 'eWeLink отказа командата.', detail: 'failed',
        retry: () => setRelay(command.variables!.on) }
        : own && result?.status === 'unverified' ? { kind: 'uncertain', text: 'Не е потвърдено: релето отчита друго състояние.' }
          : flash ? { kind: 'success' } : null

  const items: ActionMenuItem[] = [
    ...(manage && (controlStatus === 'deviceDisabled' || controlStatus === 'enabled') ? [{
      label: controlStatus === 'deviceDisabled' ? 'Разреши управление' : 'Забрани управление',
      disabled: preference.isPending || command.isPending, onSelect: () => preference.mutate(controlStatus === 'deviceDisabled'),
    }] : []),
    ...(canConfigure && device.relayCapable && device.deviceId != null ? [{
      label: 'Искай потвърждение при вкл./изкл.', checked: !!device.requiresRelayConfirmation, disabled: confirmation.isPending,
      onSelect: () => device.requiresRelayConfirmation ? setAskNoConfirmation(true) : confirmation.mutate(true),
    }] : []),
    ...(device.relayCapable ? automation.items : []),
    ...(manage && probe.item ? [probe.item] : []),
  ]
  const supported = device.supportedMetrics ?? device.measurements?.map(reading => reading.metric) ?? []

  return <Card className="device-card daikin-card ewelink-card" data-offline={offline || undefined}
    data-power={device.relayCapable && relay === false ? 'off' : undefined}>
    <CardHead icon={<DeviceKindIcon kind={device.icon} />} name={device.name}
      dot={<StatusDot tone={tone(device)} model={device.model} at={newest} timeZone={property.timeZone} />}>
      {device.relayCapable && automation.badge}
      {items.length > 0 && <ActionMenu label={`Действия за ${device.name}`} items={items} />}
      {device.relayCapable && <span className="daikin-power-wrap">
        <button type="button" className="daikin-power" aria-pressed={relay === true}
          aria-label={`${relay ? 'Изключи' : 'Включи'} ${device.name}`} aria-busy={busy || undefined}
          title={locked ?? (relay ? 'Изключи' : 'Включи')}
          disabled={!!locked || relay === null || command.isPending || preference.isPending} onClick={() => setRelay(!relay)}>
          {busy ? <Spinner size={20} /> : writesOff ? <Lock size={18} aria-hidden /> : <Power size={20} aria-hidden />}
        </button>
        {/* The confirmation shield sits on the power button's corner, so the name keeps its room in the head. */}
        {device.requiresRelayConfirmation && <span className="daikin-power-badge" role="img" aria-label="Иска потвърждение"
          title="Иска потвърждение"><ShieldCheck size={12} aria-hidden /></span>}
      </span>}
    </CardHead>
    {!device.relayCapable && <ReadOnlyChip />}
    <ControlFeedback feedback={feedback} dismiss={setDismissed} />
    {(confirmation.isError || preference.isError) && <p className="daikin-feedback" data-kind="error" role="alert">
      {confirmation.isError ? 'Настройката за потвърждение не беше запазена.' : 'Управлението не беше променено. Опитай след текущата синхронизация.'}</p>}
    {offline && <OfflineChip since={newest} timeZone={property.timeZone} />}
    <div className="ewelink-values" data-stale={stale || offline || undefined}>
      {power ? <ReadingValue big tile={<TileIcon model={{ icon: 'power', tone: 'power' }} />} label="Активна мощност" text={shown(power)} />
        : temperature ? <ReadingValue big tile={<TileIcon model={{ icon: 'thermometer', tone: 'temperature' }} />} label="Температура" text={shown(temperature)} />
          : !humidity && <span className="muted">Няма данни за мощност</span>}
      {stale && <FreshnessChip at={primary?.observedAt} timeZone={property.timeZone} />}
    </div>
    {(voltage || current || (temperature && humidity) || (!temperature && humidity)) && <p className="daikin-ambient" data-stale={stale || undefined}>
      {voltage && <span title="Напрежение"><VoltageGlyph size={15} aria-hidden /> {shown(voltage)}</span>}
      {current && <span title="Ток"><CurrentGlyph size={15} aria-hidden /> {shown(current)}</span>}
      {humidity && <span title="Влажност"><Droplet size={15} aria-hidden /> {shown(humidity)}</span>}
    </p>}
    {supported.includes('activePower') && <TodayEnergy energy={device.todayEnergy} timeZone={property.timeZone} />}
    <ConfirmDialog open={asking !== null} title={`${asking ? 'Включи' : 'Изключи'} ${device.name}?`} confirmLabel={asking ? 'Включи' : 'Изключи'}
      cancelLabel="Отказ" destructive={asking === false} onCancel={() => setAsking(null)}
      onConfirm={async () => {
        const on = asking!
        setAsking(null)
        command.mutate({ on, confirmed: true })
      }}>
      <p>Сега: {relay === null ? 'неизвестно' : relay ? 'включено' : 'изключено'}{power && ` · ${shown(power)}`}{stale && primary?.observedAt ? ` (${formatRelative(primary.observedAt)})` : ''}</p>
    </ConfirmDialog>
    <ConfirmDialog open={askNoConfirmation} title="Без потвърждение?" confirmLabel="Продължи" cancelLabel="Отказ"
      onCancel={() => setAskNoConfirmation(false)}
      onConfirm={async () => { await confirmation.mutateAsync(false); setAskNoConfirmation(false) }}
      errorText={() => 'Настройката не беше запазена. Само собственик на имота може да я промени.'}>
      <p>Командите към {device.name} ще се изпълняват без потвърждение. Продължи?</p>
    </ConfirmDialog>
    {device.relayCapable && automation.dialog}
    {manage && probe.dialogs}
    {assignable && <AssignHere property={property.id} assign={() => api.assignEwelink(property.id, device.id, null)} />}
    <Details open={detailed} rows={[
      ['Модел', device.model || '—'],
      ['Облачна снимка', formatDateTime(device.seenAt, property.timeZone)],
      ...(device.hasRelay ? [['Реле', <RelayDetail key="relay" device={device} timeZone={property.timeZone} />] as [string, ReactNode]] : []),
      ...measurementRows.filter(([metric]) => supported.includes(metric)).map(([metric, label]) =>
        [label, <MeasurementDetail key={metric} device={device} metric={metric} timeZone={property.timeZone} />] as [string, ReactNode]),
      ...(device.electricalReporting ? [['Отчитане на мощност', `${electricalStatuses[device.electricalReporting.status]}${
        device.electricalReporting.providerCode != null ? ` (CoolKit code ${device.electricalReporting.providerCode})` : ''}`] as [string, ReactNode]] : []),
      ...(controlStatus ? [['Управление', controlLabels[controlStatus] ?? controlStatus] as [string, ReactNode]] : []),
      ...(device.relayCapable ? [['Потвърждение', device.requiresRelayConfirmation ? 'Иска се при всяко вкл./изкл.' : 'Не се иска']] as [string, ReactNode][] : []),
      ...(result ? [['Последна команда', relayOutcomeLabels[result.status] ?? result.status]] as [string, ReactNode][] : []),
    ]} />
  </Card>
})

const relayOutcomeLabels: Record<string, string> = {
  pending: 'Изпраща се', confirmed: 'Потвърдена', failed: 'Неуспешна', unverified: 'Непотвърдена',
}

const measurementRows = [
  ['temperature', 'Температура'], ['humidity', 'Влажност'], ['activePower', 'Активна мощност'],
  ['voltage', 'Напрежение'], ['current', 'Ток'], ['energy', 'Натрупана енергия'],
] as const

function RelayDetail({ device, timeZone }: { device: EwelinkDevice; timeZone: string }) {
  const reported = relayState(device)
  return <>{reported === null ? '—' : reported ? 'Вкл.' : 'Изкл.'}
    {device.observedRelayAt && <small className="muted"> · {device.observedRelayQuality === 'fresh' ? 'на живо' : 'последно известно'} · <time
      dateTime={device.observedRelayAt}>{formatDateTime(device.observedRelayAt, timeZone)}</time></small>}</>
}

function MeasurementDetail({ device, metric, timeZone }: { device: EwelinkDevice; metric: Metric; timeZone: string }) {
  const reading = device.measurements?.find(item => item.metric === metric)
  if (!reading || reading.quality === 'missing' || reading.number === null) return <>—</>
  const live = device.socketMetrics?.includes(metric)
  const server = device.serverReceivedMetrics?.includes(metric)
  const provenance = [lastKnown(device, reading) ? 'последно известно' : live ? 'на живо' : 'облачна снимка', server && 'получено от сървъра']
    .filter(Boolean).join(' · ')
  return <>{shown(reading)}{reading.observedAt && <small className="muted"> · {provenance} · <time
    dateTime={reading.observedAt}>{formatDateTime(reading.observedAt, timeZone)}</time></small>}</>
}

/** True for a few seconds after this card's own command is confirmed. */
function useOwnConfirmation(confirmedId: string | null) {
  const [visible, setVisible] = useState(false)
  const shownFor = useRef<string | null>(null)
  useEffect(() => {
    if (!confirmedId || shownFor.current === confirmedId) return
    shownFor.current = confirmedId
    setVisible(true)
    const timer = setTimeout(() => setVisible(false), successMs)
    return () => clearTimeout(timer)
  }, [confirmedId])
  return visible
}
