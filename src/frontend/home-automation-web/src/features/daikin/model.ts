import type { DaikinDevice, DaikinOutcome, DaikinRange } from '../../shared/types'
import { humanize } from '../../shared/utils'

/** Presentation-only helpers for the Daikin page. Command eligibility stays in DaikinPanel's `blocked()` and on the server. */

export type DaikinView = 'compact' | 'detailed'
export const daikinViewKey = 'homeautomation:daikin-view'

export type StatusTone = 'ok' | 'stale' | 'offline'
export const statusLabels: Record<StatusTone, string> = { ok: 'Онлайн, пресни данни', stale: 'Остарели данни', offline: 'Офлайн' }

/** Green only for an online device with fresh data; red for a reported offline; amber for everything in between. */
export function statusTone(device: Pick<DaikinDevice, 'connectivity' | 'quality'>): StatusTone {
  if (device.connectivity === 'offline') return 'offline'
  return device.connectivity === 'online' && device.quality === 'fresh' ? 'ok' : 'stale'
}

export const modeLabels: Record<string, string> = {
  heating: 'Отопление', cooling: 'Охлаждане', auto: 'Авто', dry: 'Изсушаване', fanOnly: 'Само вентилатор',
}
export const modeLabel = (value: string | null | undefined) => value ? modeLabels[value] ?? humanize(value) : 'Неизвестен'

export const operationLabels: Record<string, string> = {
  power: 'Захранване', mode: 'Режим', temperature: 'Целева температура', fan: 'Скорост на вентилатора',
  fanMode: 'Режим на вентилатора',
}
const fanModeLabels: Record<string, string> = { auto: 'Авто', quiet: 'Тихо', fixed: 'Фиксиран' }
export const outcomeLabels: Record<string, string> = {
  dispatched: 'Изпратена', awaitingConfirmation: 'Чака потвърждение', confirmed: 'Потвърдена', pending: 'Изчаква',
  failed: 'Неуспешна', uncertain: 'Неясен резултат, чака отчитане от устройството', verified: 'Проверена',
  alreadyApplied: 'Устройството вече е в това състояние',
}
export const successStatuses = ['confirmed', 'verified', 'alreadyApplied']
export const waitingStatuses = ['dispatched', 'pending', 'awaitingConfirmation', 'uncertain']

/** Short Bulgarian text under a control; the code and server message go to the tooltip. */
export const commandErrors: Record<string, string> = {
  readOnly: 'Ръчният запис е изключен.',
  unsupportedCommand: 'Командата не се поддържа в текущия режим.',
  deviceUnavailable: 'ONECTA не потвърди връзката и състоянието.',
  modeChanged: 'Режимът се промени. Прегледай и опитай пак.',
  unresolvedCommand: 'Предишна команда още чака потвърждение.',
  reauthorizationRequired: 'Свържи отново акаунта в ONECTA.',
  rateLimited: 'Лимитът на заявки към ONECTA е временно достигнат.',
  manualBudgetReserved: 'Оставащите заявки са запазени за наблюдение.',
  forbidden: 'Нямаш права да управляваш устройството.',
}
export const genericCommandError = 'Командата не беше потвърдена.'

export const decimalsOf = (step: number) => (String(step).split('.')[1] ?? '').length

export function formatTemperature(value: number | null | undefined, decimals?: number) {
  if (value === null || value === undefined || !Number.isFinite(value)) return '—'
  const text = decimals === undefined ? String(value) : value.toFixed(decimals)
  return `${text.replace('-', '−')} °C`
}

export function formatValue(operation: string, value: string, decimals = 1) {
  if (operation === 'power') return value === 'on' ? 'вкл.' : value === 'off' ? 'изкл.' : value
  if (operation === 'mode') return modeLabel(value)
  if (operation === 'temperature') return formatTemperature(Number(value), decimals)
  if (operation === 'fan') return `скорост ${value}`
  if (operation === 'fanMode') return fanModeLabels[value] ?? humanize(value)
  return value
}

/** The values the existing range allows, as the existing temperature control computed them. */
export function rangeAllows(range: DaikinRange, value: number | null): value is number {
  return value !== null && range.step > 0 && value >= range.min && value <= range.max &&
    Math.abs((value - range.min) / range.step - Math.round((value - range.min) / range.step)) < 1e-7
}

export type FanChoice = { value: string; label: string; kind: 'auto' | 'quiet' | 'fixed' | 'other'; level?: number; levels?: number }

/** The advertised fixed speeds, in order. */
export function fixedSpeeds(range: DaikinRange | null): FanChoice[] {
  if (!range || range.step <= 0 || range.max < range.min) return []
  const count = Math.floor((range.max - range.min) / range.step + 1e-7) + 1
  if (count > 20) return []
  return Array.from({ length: count }, (_, index) => {
    const value = Number((range.min + index * range.step).toFixed(8))
    return { value: String(value), label: `Фиксирана ${value}`, kind: 'fixed' as const, level: index + 1, levels: count }
  })
}

/**
 * Every fan setting the unit advertises for its current operating mode, in one list: Авто and Тихо from
 * fanSpeed.currentMode values, then the fixed speeds when fixed is selectable (or already active). Older API
 * responses without `fanModes` offer only the fixed speeds of a unit that is already in fixed mode.
 */
export function fanChoices(device: Pick<DaikinDevice, 'fanMode' | 'controls'>): FanChoice[] {
  const modes = device.controls.fanModes ?? []
  return [
    ...(modes.includes('auto') ? [{ value: 'auto', label: 'Авто', kind: 'auto' as const }] : []),
    ...(modes.includes('quiet') ? [{ value: 'quiet', label: 'Тихо', kind: 'quiet' as const }] : []),
    ...(modes.includes('fixed') || device.fanMode === 'fixed' ? fixedSpeeds(device.controls.fan) : []),
  ]
}

/** The operation a fan choice sends: a mode for Авто/Тихо, a fixed speed otherwise (the server switches to fixed first). */
export const fanOperation = (value: string) => value === 'auto' || value === 'quiet' ? 'fanMode' : 'fan'

/** What the fan reports now. A fixed speed is placed on the advertised scale when there is one. */
export function fanCurrent(device: Pick<DaikinDevice, 'fanMode' | 'fan' | 'controls'>): FanChoice | null {
  const mode = device.fanMode
  if (!mode) return null
  if (mode === 'auto') return { value: 'auto', label: 'Авто', kind: 'auto' }
  if (mode === 'quiet') return { value: 'quiet', label: 'Тихо', kind: 'quiet' }
  if (mode === 'fixed') {
    if (device.fan === null) return { value: 'fixed', label: 'Фиксирана', kind: 'fixed' }
    const choice = fixedSpeeds(device.controls.fan).find(item => Number(item.value) === device.fan)
    return choice ?? { value: String(device.fan), label: `Фиксирана ${device.fan}`, kind: 'fixed', level: device.fan, levels: 5 }
  }
  return { value: mode, label: humanize(mode), kind: 'other' }
}

export type DaikinSummary = { on: number; total: number; average: number | null }

/** “X от Y включени · средно вътре Z °C” over the assigned air conditioners. */
export function daikinSummary(devices: readonly DaikinDevice[]): DaikinSummary | null {
  const units = devices.filter(device => device.equipment === 'airConditioner')
  if (!units.length) return null
  const indoor = units.map(device => device.indoor).filter((value): value is number => value !== null && Number.isFinite(value))
  return {
    on: units.filter(device => device.power === 'on').length, total: units.length,
    average: indoor.length ? Math.round(indoor.reduce((sum, value) => sum + value, 0) / indoor.length * 10) / 10 : null,
  }
}
export const summaryText = ({ on, total, average }: DaikinSummary) =>
  `${on} от ${total} включени` + (average === null ? '' : ` · средно вътре ${formatTemperature(average)}`)

/** The newest outcome per operation among the outcomes the card already shows. */
export function latestByOperation(outcomes: readonly DaikinOutcome[]) {
  const latest = new Map<string, DaikinOutcome>()
  for (const outcome of outcomes) {
    const current = latest.get(outcome.operation)
    if (!current || Date.parse(outcome.updatedAt) >= Date.parse(current.updatedAt)) latest.set(outcome.operation, outcome)
  }
  return latest
}
