import type { Metric } from '../shared/types'

/** Visual identity of a dashboard value. Chosen from the measurement type and unit, never from the user's label. */
export type TileIconId =
  | 'thermometer' | 'thermometerOutdoor' | 'thermometerWater' | 'targetTemperature' | 'heater'
  | 'solar' | 'power' | 'energy' | 'load' | 'grid' | 'frequency' | 'inverterInOut'
  | 'battery' | 'batteryFlow' | 'voltage' | 'current' | 'humidity'
  | 'fan' | 'mode' | 'warning' | 'neutral'

/** Each tone maps to one colour pair in styles.css (`--tone-<name>-bg` / `--tone-<name>-fg`). */
export type TileTone =
  | 'temperature' | 'outdoor' | 'water' | 'target' | 'heating' | 'solar' | 'power'
  | 'grid' | 'battery' | 'voltage' | 'humidity' | 'neutral'

export type TileMeasurement = {
  metric?: Metric | string | null; unit?: string | null
  /** Pass only a reading the tile actually shows; stale or invalid readings leave these null. */
  number?: number | null; flag?: boolean | null
}

export type TileIcon = {
  icon: TileIconId; tone: TileTone
  /** On/off measurements: true only for a shown ON reading; the badge is greyed otherwise. */
  active?: boolean
  /** Battery charge as a 0–1 fill, or null when no valid percentage is shown. */
  level?: number | null
}

type Entry = { icon: TileIconId; tone: TileTone; kind?: 'state' | 'level' }

const byMetric: Record<Metric, Entry> = {
  temperature: { icon: 'thermometer', tone: 'temperature' },
  outdoorTemperature: { icon: 'thermometerOutdoor', tone: 'outdoor' },
  leavingWaterTemperature: { icon: 'thermometerWater', tone: 'water' },
  targetLeavingWaterTemperature: { icon: 'thermometerWater', tone: 'water' },
  targetTemperature: { icon: 'targetTemperature', tone: 'target' },
  heatingEmergency: { icon: 'heater', tone: 'heating', kind: 'state' },
  heatingWarning: { icon: 'heater', tone: 'heating', kind: 'state' },
  pvPower: { icon: 'solar', tone: 'solar' },
  pvEnergyToday: { icon: 'solar', tone: 'solar' },
  householdPower: { icon: 'power', tone: 'power' },
  activePower: { icon: 'power', tone: 'power' },
  acChargingPower: { icon: 'power', tone: 'power' },
  energy: { icon: 'energy', tone: 'power' },
  outputEnergyToday: { icon: 'energy', tone: 'power' },
  inverterLoadPercent: { icon: 'load', tone: 'power' },
  gridImportPower: { icon: 'grid', tone: 'grid' },
  acInputPower: { icon: 'grid', tone: 'grid' },
  gridAvailable: { icon: 'grid', tone: 'grid', kind: 'state' },
  gridFrequency: { icon: 'frequency', tone: 'grid' },
  switchOn: { icon: 'inverterInOut', tone: 'power', kind: 'state' },
  batterySoc: { icon: 'battery', tone: 'battery', kind: 'level' },
  batteryPower: { icon: 'batteryFlow', tone: 'battery' },
  batteryDischargedEnergyToday: { icon: 'batteryFlow', tone: 'battery' },
  voltage: { icon: 'voltage', tone: 'voltage' },
  gridVoltage: { icon: 'voltage', tone: 'voltage' },
  acOutputVoltage: { icon: 'voltage', tone: 'voltage' },
  pvVoltage: { icon: 'voltage', tone: 'voltage' },
  pv1Voltage: { icon: 'voltage', tone: 'voltage' },
  current: { icon: 'current', tone: 'power' },
  humidity: { icon: 'humidity', tone: 'humidity' },
  fanSpeed: { icon: 'fan', tone: 'neutral' },
  operatingMode: { icon: 'mode', tone: 'neutral' },
  heatingControlMode: { icon: 'mode', tone: 'neutral' },
  waterSetpointMode: { icon: 'mode', tone: 'neutral' },
  warningStatus: { icon: 'warning', tone: 'neutral' },
}

/** Fallback for metrics this build does not know yet, by unit only. */
const byUnit: Record<string, Entry> = {
  '°c': { icon: 'thermometer', tone: 'temperature' }, '°f': { icon: 'thermometer', tone: 'temperature' },
  v: { icon: 'voltage', tone: 'voltage' }, a: { icon: 'current', tone: 'power' },
  w: { icon: 'power', tone: 'power' }, kw: { icon: 'power', tone: 'power' },
  wh: { icon: 'energy', tone: 'power' }, kwh: { icon: 'energy', tone: 'power' },
  hz: { icon: 'frequency', tone: 'grid' },
}

const neutral: Entry = { icon: 'neutral', tone: 'neutral' }

export function getTileIcon(measurement: TileMeasurement): TileIcon {
  const { metric, unit } = measurement
  const entry = (metric && Object.hasOwn(byMetric, metric) ? byMetric[metric as Metric] : undefined)
    ?? (unit ? byUnit[unit.trim().toLowerCase()] : undefined) ?? neutral
  const result: TileIcon = { icon: entry.icon, tone: entry.tone }
  if (entry.kind === 'state') result.active = measurement.flag === true
  if (entry.kind === 'level') {
    const value = measurement.number
    result.level = typeof value === 'number' && Number.isFinite(value) ? Math.min(Math.max(value, 0), 100) / 100 : null
  }
  return result
}
