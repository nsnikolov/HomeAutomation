import { formatDate, formatTime } from '../../shared/dates'
import type { HeatPumpEnergyPoint, HeatPumpEnergyView } from '../../shared/types'

/**
 * Temporary: shows the raw ONECTA d/w/m arrays with their assumed labels in the consumption dialog, so the interpretation can
 * be compared with the Onecta app. Set to false (or delete the section) once the labels are confirmed.
 */
export const SHOW_ENERGY_DIAGNOSTICS = true

export const missingHeatNote = 'Произведената топлина не е налична от облака (нужен е локален достъп: Modbus/P1P2/ESPAltherma)'

// The server sends property-local wall-clock times without an offset; format them as UTC so the browser zone never shifts them.
const wall = (value: string) => new Date(`${value.slice(0, 19)}Z`)
// The shared helpers, applied in UTC to these wall-clock values, give the app-wide numeric format.
const dayMonth = (value: Date) => formatDate(value, 'UTC').slice(0, 5)
const weekday = new Intl.DateTimeFormat('en-GB', { weekday: 'short', timeZone: 'UTC' })
const weekdayDay = { format: (value: Date) => `${weekday.format(value)} ${dayMonth(value)}` }
const clock = { format: (value: Date) => formatTime(value, 'UTC') }
const monthYear = { format: (value: Date) => formatDate(value, 'UTC').slice(3) }

/** “29.11, 14:00–16:00”, “Sun 29.11” or “23–29.11”, in property-local time. */
export function intervalLabel(point: Pick<HeatPumpEnergyPoint, 'localStart' | 'localEnd'>, resolution: HeatPumpEnergyView['resolution']) {
  const start = wall(point.localStart)
  const end = wall(point.localEnd)
  if (resolution === '2h') return `${dayMonth(start)}, ${clock.format(start)}–${clock.format(end)}`
  if (resolution === 'day') return weekdayDay.format(start)
  const last = new Date(end.getTime() - 86_400_000)
  return start.getUTCMonth() === last.getUTCMonth() ? `${dayMonth(start).slice(0, 2)}–${dayMonth(last)}` : `${dayMonth(start)} – ${dayMonth(last)}`
}

/** Labels for the raw arrays: d by slot, w by day, m by month. */
export function bucketLabel(array: 'd' | 'w' | 'm', localStart: string, localEnd: string) {
  if (array === 'd') return intervalLabel({ localStart, localEnd }, '2h')
  return array === 'w' ? weekdayDay.format(wall(localStart)) : monthYear.format(wall(localStart))
}

export const kwh = (value: number | null | undefined) =>
  value == null ? '—' : `${new Intl.NumberFormat('en-GB', { maximumFractionDigits: 2 }).format(value)} kWh`

export const cop = (value: number | null | undefined) => value == null ? '—' : value.toFixed(2)

/** “днес X kWh · вчера Y kWh · 7 дни Z kWh” from a day view whose last day is today. */
export function energySummary(view: HeatPumpEnergyView) {
  const day = (offset: number) => {
    const target = new Date(`${view.to}T00:00:00Z`)
    target.setUTCDate(target.getUTCDate() - offset)
    const key = target.toISOString().slice(0, 10)
    return view.points.find(point => point.localStart.slice(0, 10) === key)?.electricalKwh ?? null
  }
  return `днес ${kwh(day(0))} · вчера ${kwh(day(1))} · 7 дни ${kwh(view.totals.electricalKwh)}`
}
