import type { Metric, TuyaDevice, TuyaReading } from '../../shared/types'
import { formatReading, metricLabels } from '../Devices'
import type { StatusTone } from '../../shared/Freshness'

/** Presentation-only device kind. The Tuya view carries no category, so it is inferred from the product name, the device name and the readings. */
export type TuyaKind = 'sensor' | 'trv' | 'remote' | 'airConditioner' | 'generic'

export const kindLabels: Record<TuyaKind, string> = {
  sensor: 'Сензор за температура и влажност', trv: 'Термоглава (TRV)', remote: 'Smart IR дистанционно',
  airConditioner: 'Климатик', generic: 'Устройство',
}

export function tuyaKind(device: Pick<TuyaDevice, 'name' | 'model' | 'readings'>): TuyaKind {
  const text = `${device.model} ${device.name}`.toLowerCase()
  if (/\bir\b|infrared|remote|пулт|дистанционно/.test(text)) return 'remote'
  if (/\btrv\b|valve|radiator|thermostatic|термоглава|вентил/.test(text)) return 'trv'
  if (/air ?condition|\bac\b|panasonic|климатик/.test(text)) return 'airConditioner'
  return device.readings.some(reading => reading.metric === 'temperature' || reading.metric === 'humidity') ? 'sensor' : 'generic'
}

const labels: Partial<Record<Metric, string>> = {
  temperature: 'Температура', humidity: 'Влажност', batterySoc: 'Батерия', switchOn: 'Превключвател',
  voltage: 'Напрежение', current: 'Ток', activePower: 'Активна мощност',
}

/** A human label for a reading; Tuya data-point codes appear only in the card's Details. */
export const readingLabel = (metric: Metric) => labels[metric] ?? metricLabels[metric]

export const hasValue = (reading: TuyaReading) => reading.number !== null || reading.flag !== null

/** The first reading of a metric that carries a value. */
export function reading(device: TuyaDevice, metric: Metric) {
  return device.readings.find(item => item.metric === metric && hasValue(item))
}

export function readingText(reading: TuyaReading) {
  if (!hasValue(reading)) return '—'
  if (reading.flag !== null) return reading.flag ? 'Вкл.' : 'Изкл.'
  return formatReading({ ...reading, observedAt: reading.reportedAt, code: null, quality: 'fresh' })
}

/** Below this charge a battery is marked: yellow, and red at or below `criticalBattery`. */
export const lowBattery = 20
export const criticalBattery = 10

export function batteryLevel(device: TuyaDevice) {
  const value = reading(device, 'batterySoc')?.number
  return value === null || value === undefined || !Number.isFinite(value) ? null : value
}

export function batteryTone(level: number | null) {
  return level === null || level >= lowBattery ? undefined : level <= criticalBattery ? 'alarm' as const : 'warn' as const
}

/** The newest report time of any reading, otherwise the cloud snapshot time. */
export function newest(device: TuyaDevice) {
  return device.readings.map(item => item.reportedAt).filter((at): at is string => !!at).sort().at(-1) ?? device.receivedAt
}

/** Offline when the cloud says so; fresh only when online with a fresh snapshot and no stale value; otherwise stale. */
export function tuyaTone(device: TuyaDevice): StatusTone {
  if (device.connectivity === 'offline') return 'offline'
  const stale = device.quality !== 'fresh' || device.readings.some(item => hasValue(item) && item.quality === 'stale')
  return device.connectivity === 'online' && !stale ? 'ok' : 'stale'
}

/** “X онлайн · Y офлайн · Z със слаба батерия” over the assigned devices. */
export function tuyaSummary(devices: readonly TuyaDevice[]) {
  const online = devices.filter(device => device.connectivity === 'online').length
  const offline = devices.filter(device => device.connectivity === 'offline').length
  const low = devices.filter(device => batteryTone(batteryLevel(device)) !== undefined).length
  return `${online} онлайн · ${offline} офлайн · ${low} със слаба батерия`
}

export const specificationTexts = {
  unavailable: 'Device specification is unavailable.',
  noDatapoints: 'No supported datapoints were reported in the specification.',
}

/** Why a device shows no data: no specification, or a specification without supported data points. */
export function supportChip(device: TuyaDevice) {
  if (!device.specificationsAvailable) return { label: 'Няма спецификация', title: specificationTexts.unavailable }
  if (!device.readings.length) return { label: 'Не се поддържа', title: specificationTexts.noDatapoints }
  return null
}
