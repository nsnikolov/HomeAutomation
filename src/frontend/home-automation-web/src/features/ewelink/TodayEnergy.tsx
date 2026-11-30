import { CircleGauge } from 'lucide-react'
import type { DeviceEnergyDay } from '../../shared/types'
import { formatWhen } from '../../shared/dates'

/**
 * An estimate below this share of the elapsed day would undercount badly (power reports are often sparse), so the card shows
 * “—” and explains it instead of a misleading number.
 */
export const MIN_ESTIMATE_COVERAGE = 0.5

const kwh = (value: number) => `${new Intl.NumberFormat('en-GB', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value)} kWh`
const percent = (value: number) => `${Math.round(value * 100)}%`

/** What the “Днес” row shows and why, from the stored day (times in the property zone, never UTC). */
export function todayEnergyText(energy: DeviceEnergyDay | null | undefined, timeZone: string) {
  if (!energy) return { value: '—', estimate: false, title: 'Консумацията за днес още не е изчислена; обновява се на около 15 минути.' }
  const updated = `обновено ${formatWhen(energy.computedAt, timeZone)}`
  if (energy.source === 'measured' && energy.kwh != null)
    return { value: kwh(energy.kwh), estimate: false, title: `Измерено от устройството · ${updated}` }
  if (energy.source === 'estimated' && energy.kwh != null) {
    if (energy.coverage >= MIN_ESTIMATE_COVERAGE)
      return { value: kwh(energy.kwh), estimate: true,
        title: `Изчислено от моментната мощност · покритие ${percent(energy.coverage)} от деня · ${updated}` }
    return { value: '—', estimate: false, title: `Пресните отчети за мощност покриват само ${percent(energy.coverage)} от изминалата част от деня; ` +
      `оценката (${kwh(energy.kwh)}) би била силно занижена · ${updated}` }
  }
  return { value: '—', estimate: false, title: `Няма записана мощност от полунощ · ${updated}` }
}

export function TodayEnergy({ energy, timeZone }: { energy: DeviceEnergyDay | null | undefined; timeZone: string }) {
  const { value, estimate, title } = todayEnergyText(energy, timeZone)
  return <p className="ewelink-today" title={title}>
    <CircleGauge size={15} aria-hidden />
    <span>Днес: <strong>{value}</strong></span>
    {estimate && <span className="daikin-chip" data-tone="info" title={title}>оценка</span>}
    <span className="sr-only"> ({title})</span>
  </p>
}
