// The property's energy report: daily totals kept by the server, a day or a Monday-to-Sunday week, cost at one tariff.
export type EnergyAmount = { kwh: number | null; source: 'measured' | 'estimated' | 'none'; coverage?: number | null; partial: boolean }
export type EnergyDeviceDay = { deviceId: number; name: string; provider: string; energy: EnergyAmount }
export type EnergyDay = {
  date: string; start: string; end: string; closed: boolean; solar: EnergyAmount; consumption: EnergyAmount; gridImport: EnergyAmount
  batteryCharged: EnergyAmount; batteryDischarged: EnergyAmount; devices: EnergyDeviceDay[]; solarShare: number | null
  surplusHours: number | null; surplusKwh: number | null; surplusSimulated: boolean; computedAt: string
  /** „Без внос от мрежата“ (0..1); `solarShare` is „Дял на солара“ = PV ÷ consumption. */
  gridIndependence?: number | null
  /** Daily counters far from the same inverter's integrated power: shown as reported, marked suspicious. */
  checks?: EnergyCheck[] | null
}
export type EnergyCheck = {
  date: string; deviceId: number; name: string; metric: string; counterKwh: number; integratedKwh: number; coverage: number | null
}
export type EnergyReportSettings = {
  gridPricePerKwh: number | null; dailyEnabled: boolean; dailyTime: string; weeklyEnabled: boolean; weeklyDay: number; weeklyTime: string
}
export type EnergyReport = {
  period: 'day' | 'week'; from: string; to: string; days: EnergyDay[]; totals: EnergyDay
  cost: { pricePerKwh: number | null; currency: string; importCost: number | null; solarSavings: number | null }
  canEdit: boolean; settings: EnergyReportSettings; timeZone: string
}

export class EnergyReportError extends Error {
  constructor(public readonly status: number, message: string) {
    super(message)
  }
}

async function call<T>(path: string, options: RequestInit = {}): Promise<T> {
  const response = await fetch(`/api/v1${path}`, { ...options, headers: { Accept: 'application/json', ...options.headers }, credentials: 'same-origin' })
  if (!response.ok) {
    const problem: { title?: unknown } | null = await response.json().catch(() => null)
    const fallback = response.status === 503 ? 'Отчетът ще е наличен след миграция 030 на базата.'
      : response.status === 403 ? 'Нямаш права за това действие.' : `Заявката не успя (${response.status}).`
    throw new EnergyReportError(response.status, typeof problem?.title === 'string' && problem.title ? problem.title : fallback)
  }
  return response.status === 204 ? undefined as T : await response.json() as T
}

export const energyReportApi = {
  report: (property: number, period: 'day' | 'week', date: string, signal?: AbortSignal) =>
    call<EnergyReport>(`/properties/${property}/energy-report?period=${period}&date=${date}`, { signal }),
  saveSettings: async (property: number, settings: EnergyReportSettings) => {
    const token = await call<{ token: string }>('/session/csrf')
    return call<void>(`/properties/${property}/energy-report/settings`, {
      method: 'PUT', headers: { 'X-CSRF-TOKEN': token.token, 'Content-Type': 'application/json' }, body: JSON.stringify(settings),
    })
  },
}

const number = new Intl.NumberFormat('bg-BG', { minimumFractionDigits: 1, maximumFractionDigits: 1 })
const money = new Intl.NumberFormat('bg-BG', { minimumFractionDigits: 2, maximumFractionDigits: 2 })

/** “~1,2 kWh” for an estimate, “17,0 kWh” for a measured value, “—” without one. */
export function kwhText(amount: EnergyAmount) {
  return amount.kwh == null ? '—' : `${amount.source === 'estimated' ? '~' : ''}${number.format(amount.kwh)} kWh`
}

export const euro = (value: number | null) => value == null ? '—' : `${money.format(value)} €`
export const decimal = (value: number) => number.format(value)
