import { PageHeader } from '../shared/PageHeader'
import { useDeviceAutomation } from './automations/DeviceAutomation'
import { lazy, Suspense, useEffect, useId, useRef, useState, type ReactNode } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useSearchParams } from 'react-router'
import { AirVent, ChartColumn, Check, Lock, Minus, Plus, Power, ThermometerSun, Droplet, X } from 'lucide-react'
import { api, ApiError } from '../shared/api'
import { ActionMenu } from '../shared/ActionMenu'
import { ConfirmDialog } from '../shared/ConfirmDialog'
import { Button, Card } from '../shared/ui'
import { humanize } from '../shared/utils'
import { formatAge, formatDateTime } from '../shared/dates'
import type { DaikinDevice, DaikinOutcome, DaikinRange, Property } from '../shared/types'
import { AssignHere } from './AssignHere'
import { HistoryChart } from './Energy'
import { DeviceCardOrder, useDevicePreferences } from './DeviceCardOrder'
import { TileIcon } from './TileIcon'
import { Modal } from '../shared/Modal'
import { energySummary } from './daikin/energy'
import { OfflineChip, StatusDot } from '../shared/Freshness'
import { useViewMode, ViewToggle } from '../shared/ViewToggle'
import { CardHead, ControlFeedback, Details, ReadOnlyChip, type Feedback } from './cards/CardParts'
import { ChoiceMenu } from './daikin/ChoiceMenu'
import { FanIcon, HeatPumpGlyph, ModeIcon, Spinner } from './daikin/icons'
import {
  commandErrors, daikinSummary, daikinViewKey, decimalsOf, fanChoices, fanCurrent, fanOperation, formatTemperature, formatValue,
  genericCommandError, latestByOperation, modeLabel, operationLabels, outcomeLabels, rangeAllows, statusTone,
  successStatuses, summaryText, waitingStatuses,
} from './daikin/model'

const statusText: Record<string, string> = {
  notConfigured: 'ONECTA developer credentials are required.',
  disconnected: 'Connect your ONECTA account to discover devices.',
  connected: 'ONECTA connected.',
  rateLimited: 'ONECTA request quota is temporarily limited.',
  reauthorizationRequired: 'Reconnect ONECTA to restore access.',
  unavailableForProperty: 'This property has no assigned ONECTA devices.',
  unavailable: 'ONECTA is temporarily unavailable.',
  syncing: 'Synchronizing with ONECTA.',
  waitingForSchema: 'Apply the ONECTA database migration before connecting an account.',
}

const waterCurves = [
  { metric: 'leavingWaterTemperature', label: 'Leaving water', color: '#11846d' },
  { metric: 'targetLeavingWaterTemperature', label: 'Water target', color: '#5373c7' },
] as const

const lockReason = 'Само наблюдение: ръчният запис е изключен или акаунтът няма права за управление.'
const successMs = 4000

export function DaikinPanel({ property }: { property: Property }) {
  const preferences = useDevicePreferences(property.id, 'daikin')
  const cache = useQueryClient()
  const [params, setParams] = useSearchParams()
  const key = ['property', property.id, 'daikin']
  const query = useQuery({
    queryKey: key, queryFn: ({ signal }) => api.daikin(property.id, signal),
    refetchInterval: current => current.state.data?.devices.some(device =>
      device.openCommands?.some(command => command.status === 'awaitingConfirmation')) ? 5_000 : 30_000,
  })
  const state = query.data
  const action = useMutation({
    mutationFn: async (operation: 'connect' | 'complete' | 'disconnect' | 'refresh') => {
      if (operation === 'connect') {
        const result = await api.connectDaikin(property.id)
        window.location.assign(result.authorizationUrl)
      } else {
        await api.updateDaikin(property.id, operation)
        if (operation === 'complete') setParams({}, { replace: true })
      }
    },
    onSettled: () => cache.invalidateQueries({ queryKey: key }),
  })
  const [confirming, setConfirming] = useState<'reconnect' | 'disconnect' | null>(null)
  const [view, changeView] = useViewMode(daikinViewKey)
  const summary = state ? daikinSummary(state.devices) : null

  return <section aria-label="Daikin ONECTA">
    <PageHeader title="Daikin ONECTA"
      status={<p>{query.isError ? 'ONECTA status could not be loaded.' : state ? statusText[state.status] ?? humanize(state.status) : 'Loading ONECTA…'}</p>}
      summary={summary && summaryText(summary)}
      sync={state?.lastSuccess && <p>Last synchronized {formatDateTime(state.lastSuccess, property.timeZone)}</p>}
      view={!!(state?.devices.length) && <ViewToggle value={view} onChange={changeView} />}
      actions={state?.manage && <div className="filters">
        {params.get('onecta') === 'finish' && <Button onClick={() => action.mutate('complete')} disabled={action.isPending}>Finish connecting</Button>}
        {state.status === 'disconnected'
          ? <Button variant="outline" onClick={() => action.mutate('connect')} disabled={action.isPending}>Connect account</Button>
          : <>
            <Button variant="outline" onClick={() => action.mutate('refresh')} disabled={action.isPending}>Refresh discovery</Button>
            <ActionMenu label="ONECTA account actions" items={[
              { label: 'Reconnect account…', disabled: action.isPending, onSelect: () => setConfirming('reconnect') },
              { label: 'Disconnect account…', destructive: true, disabled: action.isPending, onSelect: () => setConfirming('disconnect') },
            ]} />
          </>}
        {action.isError && <p role="alert">ONECTA account action failed. Check the connection status.</p>}
      </div>} />
    <ConfirmDialog open={confirming === 'reconnect'} title="Reconnect the ONECTA account?" confirmLabel="Continue to Daikin"
      onCancel={() => setConfirming(null)} onConfirm={async () => { await action.mutateAsync('connect') }}
      errorText={() => 'ONECTA reconnection could not start. Check the connection status and try again.'}>
      <p>You will be sent to Daikin to sign in and approve access again. The new authorization replaces the current one when you finish
        connecting.</p>
      <p>Devices, room assignments, history and stored settings stay as they are.</p>
    </ConfirmDialog>
    <ConfirmDialog open={confirming === 'disconnect'} title="Disconnect the ONECTA account?" confirmLabel="Disconnect account" destructive
      typedConfirmation="DISCONNECT" onCancel={() => setConfirming(null)}
      onConfirm={async () => { await action.mutateAsync('disconnect'); setConfirming(null) }}
      errorText={() => 'The ONECTA account could not be disconnected. Check the connection status and try again.'}>
      <ul>
        <li>Synchronization and manual controls for every Daikin device stop.</li>
        <li>The stored ONECTA authorization is removed. Reconnecting requires signing in to Daikin again.</li>
        <li>Device metadata, room assignments, history and the encrypted provider settings in Settings are kept.</li>
      </ul>
    </ConfirmDialog>
    {preferences.error && <p className="muted" role="alert">{preferences.error}</p>}
    {!!state?.devices.length && <section className="room"><h2>Assigned devices</h2>
      <DeviceCardOrder items={state.devices} group="assigned" preferences={preferences} className="daikin-grid">{unit =>
        <DaikinDeviceCard device={unit} property={property} writes={state.writes} detailed={view === 'detailed'} />}</DeviceCardOrder>
    </section>}
    {!!state?.unassigned.length && <section className="room"><h2>Unassigned devices</h2>
      <DeviceCardOrder items={state.unassigned} group="unassigned" preferences={preferences}>{unit =>
        <Card className="device-card"><h3>{unit.name}</h3>
          <AssignHere property={property.id} assign={() => api.assignDaikin(property.id, unit.id, null)} /></Card>}</DeviceCardOrder>
    </section>}
  </section>
}

export function DaikinDeviceCard({ device, property, writes, detailed = false }: {
  device: DaikinDevice; property: Property; writes: boolean; detailed?: boolean
}) {
  return device.equipment === 'heatPump'
    ? <HeatPumpCard device={device} property={property} detailed={detailed} />
    : <AirConditionerCard device={device} property={property} writes={writes} detailed={detailed} />
}

function OutdoorLine({ device }: { device: DaikinDevice }) {
  if (device.outdoor === null && device.humidity === null) return null
  return <p className="daikin-ambient">
    {device.outdoor !== null && <span><ThermometerSun size={15} aria-hidden /> навън {formatTemperature(device.outdoor)}</span>}
    {device.humidity !== null && <span><Droplet size={15} aria-hidden /> влажност {device.humidity}%</span>}
  </p>
}

/** “Локално · преди 20 s” or “Облак · преди 6 мин”; the tooltip says why and gives the full local time. */
function ReadingSource({ device, timeZone, now }: { device: DaikinDevice; timeZone: string; now?: number }) {
  const at = device.readingAt ?? device.observedAt
  const local = device.readingSource === 'local'
  const age = formatAge(at, now)
  if (!age) return null
  const title = [local ? 'Локален източник (LAN)' : 'Облак ONECTA', device.readingNote, `Данни от ${formatDateTime(at, timeZone)}`]
    .filter(Boolean).join(' · ')
  return <span className="daikin-chip reading-source" data-source={local ? 'local' : 'cloud'} title={title}>
    {local ? 'Локално' : 'Облак'} · {age}
  </span>
}

function sourceRows(device: DaikinDevice, timeZone: string): [string, ReactNode][] {
  return [
    ['Модел', device.model || '—'],
    ['Източник', <>{device.readingSource === 'local' ? 'Локално (LAN, само четене)' : 'Облак ONECTA'}
      {device.readingNote ? ` · ${device.readingNote}` : ''}</>],
    [device.sourceAt ? 'Наблюдение от устройството' : 'Снимка от облака', formatDateTime(device.observedAt, timeZone)],
    ...(device.sourceAt && device.providerReceivedAt
      ? [['Последно успешно четене', formatDateTime(device.providerReceivedAt, timeZone)] as [string, ReactNode]] : []),
  ]
}

/** Operations whose own command reached a confirmed state while this card was open; each shows a check for a few seconds. */
function useConfirmationFlash(outcomes: DaikinOutcome[], ownId: string | undefined) {
  const seen = useRef<Map<string, string> | null>(null)
  const timers = useRef<ReturnType<typeof setTimeout>[]>([])
  const [flashes, setFlashes] = useState<ReadonlySet<string>>(() => new Set())
  const signature = outcomes.map(outcome => `${outcome.id}:${outcome.status}`).join('|')
  const latest = useRef(outcomes)
  latest.current = outcomes
  useEffect(() => {
    const previous = seen.current
    seen.current = new Map(latest.current.map(outcome => [outcome.id, outcome.status]))
    if (!previous) return
    const done = latest.current.filter(outcome => successStatuses.includes(outcome.status) && (previous.has(outcome.id)
      ? !successStatuses.includes(previous.get(outcome.id)!) : outcome.id === ownId)).map(outcome => outcome.operation)
    if (!done.length) return
    setFlashes(current => new Set([...current, ...done]))
    timers.current.push(setTimeout(() => setFlashes(current => {
      const next = new Set(current)
      done.forEach(operation => next.delete(operation))
      return next
    }), successMs))
  }, [signature, ownId])
  useEffect(() => () => timers.current.forEach(clearTimeout), [])
  return flashes
}

function AirConditionerCard({ device, property, writes, detailed }: {
  device: DaikinDevice; property: Property; writes: boolean; detailed: boolean
}) {
  const cache = useQueryClient()
  const submitting = useRef(false)
  const command = useMutation({
    mutationFn: ({ operation, value, expectedMode }: { operation: string; value: string; expectedMode?: string | null }) =>
      api.commandDaikin(property.id, device.id, operation, value, expectedMode),
    onSettled: async () => {
      try { await cache.invalidateQueries({ queryKey: ['property', property.id, 'daikin'] }) }
      finally { submitting.current = false }
    },
  })
  const effective = command.data && (!device.command || Date.parse(command.data.updatedAt) > Date.parse(device.command.updatedAt))
    && !(device.command?.id === command.data.id && ['verified', 'confirmed'].includes(device.command.status)) ? command.data : device.command
  const supportedAc = device.equipment === 'airConditioner'
  const visible = new Map(device.openCommands?.map(open => [open.id, open]))
  if (effective) visible.set(effective.id, effective)
  const unresolved = ['dispatched', 'pending', 'uncertain']
  const deviceBlocked = [...visible.values()].some(open => unresolved.includes(open.status))
  // Mirrors DaikinCommandStatus.Blocks on the server: fan speed and fan mode share the fanSpeed object.
  const fanFamily = (operation: string) => operation === 'fan' || operation === 'fanMode'
  const modeScoped = (operation: string) => operation === 'temperature' || fanFamily(operation)
  // An offline unit cannot take a command (the server refuses it too): its last values stay visible, its controls do not work.
  const offline = device.connectivity === 'offline'
  function blocked(operation: string) {
    return !writes || !supportedAc || offline || command.isPending || deviceBlocked || [...visible.values()].some(open =>
      open.status === 'awaitingConfirmation' && (open.operation === operation ||
        (fanFamily(operation) && fanFamily(open.operation)) ||
        (operation === 'mode' && modeScoped(open.operation)) ||
        (open.operation === 'mode' && modeScoped(operation))))
  }
  function submit(operation: string, value: string) {
    if (blocked(operation) || submitting.current) return
    submitting.current = true
    const expectedMode = modeScoped(operation) ? device.mode : undefined
    command.mutate({ operation, value, expectedMode })
  }

  const outcomes = [...visible.values()]
  const latest = latestByOperation(outcomes)
  const flashes = useConfirmationFlash(outcomes, command.data?.id)
  const [dismissed, setDismissed] = useState<string | null>(null)
  const range = device.controls.temperature
  const decimals = range ? decimalsOf(range.step) : 1
  const errorKey = command.isError ? `request:${command.submittedAt}` : ''

  /** A control may be driven by several operations (the fan menu sends `fan` or `fanMode`); it reflects the newest one. */
  function newest(operations: string[]) {
    return operations.map(operation => latest.get(operation)).filter((outcome): outcome is DaikinOutcome => !!outcome)
      .sort((a, b) => Date.parse(b.updatedAt) - Date.parse(a.updatedAt))[0]
  }
  function busy(...operations: string[]) {
    return operations.some(operation => command.isPending && command.variables?.operation === operation ||
      waitingStatuses.includes(latest.get(operation)?.status ?? ''))
  }
  function feedback(...operations: string[]): Feedback | null {
    const request = command.variables
    if (command.isPending && request && operations.includes(request.operation)) return null
    const uncertain = operations.map(operation => latest.get(operation)).find(outcome => outcome?.status === 'uncertain')
    if (uncertain) return { kind: 'uncertain', text: `Неясен резултат: ${formatValue(uncertain.operation, uncertain.value, decimals)}. ` +
      'Командите са спрени до отчитане от устройството.' }
    if (command.isError && request && operations.includes(request.operation) && dismissed !== errorKey) {
      const code = command.error instanceof ApiError ? command.error.code : undefined
      return { kind: 'error', key: errorKey, retryDisabled: blocked(request.operation),
        text: code && Object.hasOwn(commandErrors, code) ? commandErrors[code] : genericCommandError,
        detail: [operationLabels[request.operation], formatValue(request.operation, request.value, decimals), code,
          command.error instanceof Error ? command.error.message : null].filter(Boolean).join(' · '),
        retry: () => submit(request.operation, request.value) }
    }
    const outcome = newest(operations)
    if (outcome && waitingStatuses.includes(outcome.status)) return { kind: 'waiting',
      text: `Чака потвърждение: ${formatValue(outcome.operation, outcome.value, decimals)}` }
    if (outcome?.status === 'failed' && dismissed !== outcome.id) {
      // A fixed speed requested from Авто/Тихо is two audited steps; the speed failing after the switch leaves the old speed.
      const switched = latest.get('fanMode')
      const partial = outcome.operation === 'fan' && switched?.value === 'fixed' &&
        [...waitingStatuses, ...successStatuses].includes(switched.status)
      return { kind: 'error', key: outcome.id, retryDisabled: blocked(outcome.operation),
        text: partial ? `Вентилаторът мина на фиксиран режим, но скорост ${outcome.value} не е зададена.` : 'ONECTA отказа командата.',
        retry: () => submit(outcome.operation, outcome.value),
        detail: `${operationLabels[outcome.operation] ?? outcome.operation} · ${formatValue(outcome.operation, outcome.value, decimals)} · ${outcomeLabels.failed}` }
    }
    return operations.some(operation => flashes.has(operation)) ? { kind: 'success' } : null
  }
  const anyUncertain = outcomes.some(outcome => outcome.status === 'uncertain')
  const known = device.power === 'on' || device.power === 'off'
  const on = device.power === 'on'
  const next = on ? 'off' : 'on'
  const fanNow = fanCurrent(device)
  const fanOptions = fanChoices(device)
  const fanMenu = fanOptions.length > 0 && supportedAc && writes
  const modeChoices = device.controls.modes.map(value => ({ value, label: modeLabel(value), icon: <ModeIcon mode={value} /> }))
  const automation = useDeviceAutomation(property.id, 'daikin', device.id, device.name)

  return <Card className="device-card daikin-card" data-power={device.power === 'off' ? 'off' : undefined}>
    <CardHead icon={<AirVent size={20} />} name={device.name}
      dot={<StatusDot tone={statusTone(device)} model={device.model} at={device.readingAt ?? device.observedAt} timeZone={property.timeZone} />}>
      {supportedAc && automation.badge}
      {supportedAc && automation.items.length > 0 && <ActionMenu label={`Действия за ${device.name}`} items={automation.items} />}
      {supportedAc && !writes && <span className="daikin-lock" role="img" aria-label={lockReason} title={lockReason}>
        <Lock size={15} aria-hidden /></span>}
      {supportedAc && <button type="button" className="daikin-power" aria-label="Захранване" aria-pressed={on}
        aria-busy={busy('power') || undefined}
        title={offline ? 'Устройството е офлайн: командите са недостъпни' : !known ? 'Състоянието на захранването е неизвестно' : on ? 'Изключи' : 'Включи'}
        disabled={!known || !device.controls.power.includes(next) || blocked('power')} onClick={() => submit('power', next)}>
        {busy('power') ? <Spinner size={20} /> : <Power size={20} aria-hidden />}
      </button>}
    </CardHead>
    {!supportedAc && <ReadOnlyChip />}
    {device.connectivity === 'offline' ? <OfflineChip since={device.offlineSince} timeZone={property.timeZone}
      detail={`последна облачна снимка ${formatDateTime(device.observedAt, property.timeZone)}`} />
      : <ReadingSource device={device} timeZone={property.timeZone} />}
    {supportedAc && automation.dialog}
    <ControlFeedback feedback={feedback('power')} dismiss={setDismissed} />
    {device.fault && <p className="daikin-chip" data-tone="alarm">Грешка {device.fault}</p>}
    <div className="daikin-values" data-stale={device.connectivity === 'offline' || undefined}>
      <div className="daikin-reading" title="Температура в стаята">
        <TileIcon model={{ icon: 'thermometer', tone: 'temperature' }} />
        <span className="sr-only">Вътре </span><strong className="daikin-big">{formatTemperature(device.indoor)}</strong>
      </div>
      <div className="daikin-control">
        <TargetStepper key={`${device.mode}:${device.target}`} range={range} current={device.target}
          disabled={blocked('temperature')} busy={busy('temperature')} apply={value => submit('temperature', value)} />
        <ControlFeedback feedback={feedback('temperature')} dismiss={setDismissed} />
      </div>
    </div>
    <OutdoorLine device={device} />
    <div className="daikin-menus">
      <div className="daikin-control">
        {modeChoices.length && supportedAc
          ? <ChoiceMenu label="Режим" current={{ label: modeLabel(device.mode), icon: <ModeIcon mode={device.mode} /> }}
            selected={device.quality === 'fresh' ? device.mode : null} choices={modeChoices}
            disabled={blocked('mode')} busy={busy('mode')} onSelect={value => submit('mode', value)} />
          : <StaticValue label="Режим" text={modeLabel(device.mode)} icon={<ModeIcon mode={device.mode} />}
            title="Режимът не може да се променя оттук." />}
        <ControlFeedback feedback={feedback('mode')} dismiss={setDismissed} />
      </div>
      {(fanNow || fanOptions.length > 0) && <div className="daikin-control">
        {fanMenu
          ? <ChoiceMenu label="Вентилатор" current={{ label: fanNow?.label ?? 'Неизвестно', icon: <FanIcon choice={fanNow} /> }}
            selected={device.fanMode === 'fixed' ? device.fan === null ? null : String(device.fan) : device.fanMode}
            choices={fanOptions.map(choice => ({ value: choice.value, label: choice.label, icon: <FanIcon choice={choice} /> }))}
            disabled={blocked('fan')} busy={busy('fan', 'fanMode')} onSelect={value => submit(fanOperation(value), value)} />
          : <StaticValue label="Вентилатор" text={fanNow?.label ?? 'Неизвестно'} icon={<FanIcon choice={fanNow} />}
            title={supportedAc && !writes ? lockReason : 'Устройството не позволява смяна на вентилатора в текущия режим.'} />}
        <ControlFeedback feedback={feedback('fan', 'fanMode')} dismiss={setDismissed} />
      </div>}
    </div>
    {deviceBlocked && !anyUncertain && <p className="daikin-feedback" data-kind="uncertain" role="status">
      Командите са спрени, докато устройството потвърди предишна команда.</p>}
    <Details open={detailed} rows={[
      ...sourceRows(device, property.timeZone),
      ['Режим на работа', device.mode ? `${modeLabel(device.mode)} (${device.mode})` : '—'],
      ['Захранване', device.power ? formatValue('power', device.power) : '—'],
      ['Вентилатор', fanNow ? `${fanNow.label} (${device.fanMode})` : '—'],
      ...(range ? [['Диапазон на целта', `${range.min}–${range.max} °C · стъпка ${range.step}`] as [string, ReactNode]] : []),
    ]}>
      {outcomes.length > 0 && <ul className="daikin-history" aria-label="Последни команди">
        {outcomes.map(outcome => <li key={outcome.id}>
          {operationLabels[outcome.operation] ?? humanize(outcome.operation)} {formatValue(outcome.operation, outcome.value, decimals)}
          {' · '}{outcomeLabels[outcome.status] ?? humanize(outcome.status)}
          {' · '}<time dateTime={outcome.updatedAt}>{formatDateTime(outcome.updatedAt, property.timeZone)}</time></li>)}
      </ul>}
    </Details>
  </Card>
}

function StaticValue({ label, text, icon, title }: { label: string; text: string; icon: ReactNode; title: string }) {
  return <span className="daikin-static" title={title}>{icon}<span><span className="sr-only">{label}: </span>{text}</span></span>
}

function TargetStepper({ range, current, disabled, busy, apply }: {
  range: DaikinRange | null; current: number | null; disabled: boolean; busy: boolean; apply: (value: string) => void
}) {
  const [staged, setStaged] = useState<number | null>(null)
  const hintId = useId()
  const decimals = range ? decimalsOf(range.step) : 1
  const value = staged ?? current
  const hint = range ? `Диапазон ${formatTemperature(range.min)}–${formatTemperature(range.max)}, стъпка ${range.step} °C`
    : 'Целевата температура не може да се променя в текущия режим.'
  const lower = range && value !== null ? Number((value - range.step).toFixed(8)) : null
  const higher = range && value !== null ? Number((value + range.step).toFixed(8)) : null
  const changed = staged !== null && staged !== current
  return <div className="daikin-stepper" role="group" aria-label="Целева температура" aria-describedby={hintId} title={hint}>
    {busy ? <span className="monitor-tile-icon" data-tone="target" aria-hidden="true"><Spinner /></span>
      : <TileIcon model={{ icon: 'targetTemperature', tone: 'target' }} />}
    {range && <button type="button" className="daikin-step" aria-label="Намали целевата температура"
      disabled={disabled || !rangeAllows(range, lower)} onClick={() => setStaged(lower)}><Minus size={16} aria-hidden /></button>}
    <output className="daikin-target" data-staged={changed || undefined} aria-live="polite">{formatTemperature(value, decimals)}</output>
    {range && <button type="button" className="daikin-step" aria-label="Увеличи целевата температура"
      disabled={disabled || !rangeAllows(range, higher)} onClick={() => setStaged(higher)}><Plus size={16} aria-hidden /></button>}
    {range && <span className="daikin-stage-actions" data-visible={changed || undefined} aria-hidden={!changed || undefined} inert={!changed}>
      <button type="button" className="daikin-step daikin-apply" aria-label={`Приложи ${formatTemperature(staged, decimals)}`}
        disabled={!changed || disabled || !rangeAllows(range, staged)}
        onClick={() => {
          if (staged === null) return
          apply(String(staged))
          setStaged(null)
        }}><Check size={16} aria-hidden /></button>
      <button type="button" className="daikin-step" aria-label="Откажи промяната" disabled={!changed}
        onClick={() => setStaged(null)}><X size={16} aria-hidden /></button>
    </span>}
    <span id={hintId} className="sr-only">{hint}</span>
  </div>
}

function StateChip({ label, value, problem, tone }: { label: string; value: boolean | null | undefined; problem: string; tone: 'warn' | 'alarm' }) {
  const state = value == null ? 'unknown' : value ? tone : 'ok'
  return <span className="daikin-chip" data-tone={state}>{value == null ? `${label}: —` : value ? problem : `${label}: OK`}</span>
}

function HeatPumpCard({ device, property, detailed }: { device: DaikinDevice; property: Property; detailed: boolean }) {
  const water = device.water
  return <Card className="device-card daikin-card daikin-heatpump">
    <CardHead icon={<HeatPumpGlyph size={20} />} name={device.name}
      dot={<StatusDot tone={statusTone(device)} model={device.model} at={device.observedAt} timeZone={property.timeZone} />} />
    <ReadOnlyChip />
    {device.connectivity === 'offline' && <OfflineChip since={device.offlineSince} timeZone={property.timeZone} />}
    {device.fault && <p className="daikin-chip" data-tone="alarm">Грешка {device.fault}</p>}
    <div className="daikin-values" data-stale={device.connectivity === 'offline' || undefined}>
      <div className="daikin-reading">
        <TileIcon model={{ icon: 'thermometerWater', tone: 'water' }} />
        <span><strong className="daikin-big">{formatTemperature(water?.leaving)}</strong><small>Изходяща вода</small></span>
      </div>
      <div className="daikin-reading">
        <TileIcon model={{ icon: 'thermometerWater', tone: 'target' }} />
        <span><strong className="daikin-big">{formatTemperature(water?.target)}</strong><small>Целева вода</small></span>
      </div>
    </div>
    <OutdoorLine device={device} />
    <div className="daikin-chips">
      <StateChip label="Предупреждение" value={water?.warning} problem="Предупреждение: активно" tone="warn" />
      <StateChip label="Авария" value={water?.emergency} problem="Авария: активна" tone="alarm" />
    </div>
    <div className="daikin-buttons">
      <WaterHistory device={device} property={property} />
      <HeatPumpEnergyButton device={device} property={property} detailed={detailed} />
    </div>
    <Details open={detailed} rows={[
      ...sourceRows(device, property.timeZone),
      ['Управление на отоплението', water?.controlMode ? humanize(water.controlMode) : '—'],
      ['Режим на зададената стойност', water?.setpointMode ? humanize(water.setpointMode) : '—'],
      ['Режим на работа', device.mode ? modeLabel(device.mode) : '—'],
      ['Захранване', device.power ? formatValue('power', device.power) : '—'],
    ]} />
  </Card>
}

const HeatPumpEnergyDialog = lazy(() => import('./daikin/HeatPumpEnergyDialog'))

/** Opens the read-only heating energy dialog; in the detailed page view it also shows today, yesterday and 7 days. */
function HeatPumpEnergyButton({ device, property, detailed }: { device: DaikinDevice; property: Property; detailed: boolean }) {
  const [open, setOpen] = useState(false)
  const summary = useQuery({
    queryKey: ['property', property.id, 'heatpump-energy', device.id, 'day', 'summary'],
    queryFn: ({ signal }) => api.daikinHeatPumpEnergy(property.id, device.id, 'day', {}, signal),
    enabled: detailed, refetchInterval: 15 * 60_000, retry: false,
  })
  return <>
    <Button variant="outline" className="daikin-history-toggle" aria-haspopup="dialog" onClick={() => setOpen(true)}>
      <ChartColumn size={16} aria-hidden />Консумация</Button>
    {detailed && summary.data && <p className="muted energy-summary">{energySummary(summary.data)}</p>}
    <Modal open={open} title={`Консумация · ${device.name}`} wide onClose={() => setOpen(false)}>
      <Suspense fallback={<p role="status">Зареждане…</p>}>
        <HeatPumpEnergyDialog property={property} device={device.id} />
      </Suspense>
    </Modal>
  </>
}

function WaterHistory({ device, property }: { device: DaikinDevice; property: Property }) {
  const [open, setOpen] = useState(false)
  const history = useQuery({
    queryKey: ['property', property.id, 'daikin-water-history', device.id],
    queryFn: ({ signal }) => api.daikinWaterHistory(property.id, device.id, signal),
    enabled: open,
    refetchInterval: 60_000,
  })
  return <>
    <Button variant="outline" className="daikin-history-toggle" aria-expanded={open} onClick={() => setOpen(!open)}>
      {open ? 'Hide water history' : 'Show water history'}
    </Button>
    {open && <HistoryChart property={property} title="Water temperatures" curves={[...waterCurves]} hours={24} unit="°C"
      pollSeconds={history.data?.pollSeconds ?? 900} minimumPoints={2} series={history.data?.series ?? []}
      pending={history.isPending} failed={history.isError} />}
  </>
}
