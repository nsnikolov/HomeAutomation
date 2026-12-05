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

/** What the “Днес” row shows and why, from the stored day (times in the property zone, never UTC): a value, a short chip and a tooltip. */
export function todayEnergyText(energy: DeviceEnergyDay | null | undefined, timeZone: string): {
  value: string; estimate: boolean; chip: { label: string; tone: 'info' | 'warn' } | null; title: string
} {
  if (!energy) return { value: '—', estimate: false, chip: { label: 'няма данни', tone: 'warn' },
    title: 'Консумацията за днес още не е изчислена; обновява се на около 15 минути.' }
  const updated = `обновено ${formatWhen(energy.computedAt, timeZone)}`
  if (energy.source === 'measured' && energy.kwh != null)
    return { value: kwh(energy.kwh), estimate: false, chip: null, title: `Измерено от устройството · ${updated}` }
  if (energy.source === 'estimated' && energy.kwh != null) {
    if (energy.coverage >= MIN_ESTIMATE_COVERAGE)
      return { value: kwh(energy.kwh), estimate: true, chip: { label: 'оценка', tone: 'info' },
        title: `Изчислено от моментната мощност · покритие ${percent(energy.coverage)} от деня · ${updated}` }
    return { value: '—', estimate: false, chip: { label: `оценка ${percent(energy.coverage)}`, tone: 'warn' },
      title: `Пресните отчети за мощност покриват само ${percent(energy.coverage)} от изминалата част от деня; ` +
        `оценката (${kwh(energy.kwh)}) би била силно занижена · ${updated}` }
  }
  return { value: '—', estimate: false, chip: { label: 'няма данни', tone: 'warn' }, title: `Няма записана мощност от полунощ · ${updated}` }
}

export function TodayEnergy({ energy, timeZone }: { energy: DeviceEnergyDay | null | undefined; timeZone: string }) {
  const { value, chip, title } = todayEnergyText(energy, timeZone)
  return <p className="ewelink-today" title={title}>
    <CircleGauge size={15} aria-hidden />
    <span>Днес: <strong>{value}</strong></span>
    {chip && <span className="daikin-chip" data-tone={chip.tone} title={title} aria-label={`${chip.label}: ${title}`}>{chip.label}</span>}
  </p>
}
