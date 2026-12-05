import { useEffect, useRef, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { BatteryCharging, ChevronLeft, ChevronRight, Euro, Flame, Gauge, House, Info, ShieldCheck, Sun, UtilityPole } from 'lucide-react'
import type { LucideIcon } from 'lucide-react'
import { useSearchParams } from 'react-router'
import { Bar, BarChart, CartesianGrid, Legend, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts'
import { DateInput } from '../../shared/DateInput'
import { PageHeader } from '../../shared/PageHeader'
import { ViewToggle } from '../../shared/ViewToggle'
import { formatCalendarDate, formatDateTime } from '../../shared/dates'
import {
  decimal, energyReportApi, EnergyReportError, euro, kwhText, type EnergyAmount, type EnergyCheck, type EnergyDay, type EnergyReport,
  type EnergyReportSettings,
} from '../../shared/energyReport'
import type { Property } from '../../shared/types'
import { Button, Card, Input } from '../../shared/ui'
import { useNotificationReads } from '../alerts/NotificationCenter'
import { deviceLabel } from '../../shared/deviceLabels'
import { gridIndependenceFormula, gridIndependenceLabel, solarShareFormula, solarShareLabel } from '../../shared/energyShares'

/** The report lists eWeLink relays (power integration) and the Daikin heat pump (ONECTA consumption). */
const reportKinds: Record<string, string> = { ewelink: 'smartswitch', daikin: 'heatpump' }

type Period = 'day' | 'week'
const periods: readonly (readonly [Period, string])[] = [['day', 'Ден'], ['week', 'Седмица']]
// Validated categorical order (colour-blind safe on the white surface): solar, consumption, grid import.
const series = [
  { key: 'solar', name: 'Солар', color: '#a87510' },
  { key: 'consumption', name: 'Консумация', color: '#1f6fd1' },
  { key: 'gridImport', name: 'Внос от мрежата', color: '#c0475e' },
] as const
const weekdays = ['Пн', 'Вт', 'Ср', 'Чт', 'Пт', 'Сб', 'Нд']

/** Today's local date in the property zone, as yyyy-MM-dd. */
export function localToday(timeZone: string, now = new Date()) {
  return new Intl.DateTimeFormat('en-CA', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit' }).format(now)
}

function shift(date: string, days: number) {
  const value = new Date(`${date}T12:00:00Z`)
  value.setUTCDate(value.getUTCDate() + days)
  return value.toISOString().slice(0, 10)
}

function Marks({ amount }: { amount: EnergyAmount }) {
  return <>
    {amount.source === 'estimated' && <span className="daikin-chip" data-tone="warn"
      title={amount.coverage != null ? `Покритие ${Math.round(amount.coverage * 100)}%` : undefined}>оценка{amount.coverage != null
        ? ` · ${Math.round(amount.coverage * 100)}%` : ''}</span>}
    {amount.partial && <span className="daikin-chip" data-tone="neutral">частични данни</span>}
  </>
}

function Tile({ icon: Icon, tone, label, value, detail, amount, formula, warning }: {
  icon: LucideIcon; tone: string; label: string; value: string; detail?: string; amount?: EnergyAmount; formula?: string
  warning?: { label: string; title: string } | null
}) {
  return <Card className="report-tile" aria-label={label}>
    <span className="monitor-tile-icon" data-tone={tone} aria-hidden><Icon size={18} /></span>
    <div>
      <p className="report-tile-label" title={formula}>{label}{formula && <Info size={13} className="report-formula" aria-label={formula} />}</p>
      <p className="report-tile-value">{value}</p>
      {detail && <p className="muted report-tile-detail">{detail}</p>}
      {(amount || warning) && <p className="report-tile-marks">{amount && <Marks amount={amount} />}
        {warning && <span className="daikin-chip" data-tone="warn" title={warning.title}>{warning.label}</span>}</p>}
    </div>
  </Card>
}

/** „съмнително“ when a Growatt daily counter disagrees with the same inverter's integrated power; the tooltip names both values. */
function suspicious(checks: EnergyCheck[] | null | undefined, metric: string) {
  const list = (checks ?? []).filter(check => check.metric === metric)
  if (list.length === 0) return null
  return {
    label: 'съмнително',
    title: list.map(check => `${check.name} ${formatCalendarDate(check.date)}: Growatt отчита ${decimal(check.counterKwh)} kWh, а мощността му `
      + `дава ~${decimal(check.integratedKwh)} kWh`).join('; ') + '. Стойността е показана, както я дава Growatt.',
  }
}

/**
 * “Отчет”: a day or a Monday-to-Sunday week of solar, consumption, grid import, battery, devices and the solar surplus automation, with the
 * grid cost at the property's tariff. Estimates and partial days are marked; dates are local, as дд.мм.гггг.
 */
export function EnergyReportPage({ property }: { property: Property }) {
  const [params, setParams] = useSearchParams()
  const period: Period = params.get('period') === 'week' ? 'week' : 'day'
  const date = /^\d{4}-\d{2}-\d{2}$/.test(params.get('date') ?? '') ? params.get('date')! : localToday(property.timeZone)
  const set = (patch: Record<string, string>) => setParams(current => {
    const next = new URLSearchParams(current)
    for (const [key, value] of Object.entries(patch)) next.set(key, value)
    return next
  }, { replace: true })
  const report = useQuery({
    queryKey: ['property', property.id, 'energy-report', period, date],
    queryFn: ({ signal }) => energyReportApi.report(property.id, period, date, signal), retry: false,
  })
  // A summary notification links here with ?notification=<id>; opening it marks exactly that one read.
  const reads = useNotificationReads()
  const notification = Number(params.get('notification'))
  const handled = useRef(false)
  useEffect(() => {
    if (!notification || handled.current) return
    handled.current = true
    void reads.markOne(notification)
    setParams(current => { const next = new URLSearchParams(current); next.delete('notification'); return next }, { replace: true })
  }, [notification, reads, setParams])

  const data = report.data
  return <section className="energy-report" aria-label="Отчет">
    <PageHeader title="Отчет" description="Дневни и седмични суми за имота: солар, консумация, внос от мрежата, батерия и устройства."
      view={<ViewToggle<Period> value={period} onChange={value => set({ period: value })} options={periods} label="Период на отчета" />} />
    <div className="filters report-toolbar">
      <Button variant="outline" aria-label="Предишен период" onClick={() => set({ date: shift(date, period === 'week' ? -7 : -1) })}><ChevronLeft size={16} /></Button>
      <label>{period === 'week' ? 'Седмица, която съдържа' : 'Дата'}<DateInput value={date} onChange={value => value && set({ date: value })} /></label>
      <Button variant="outline" aria-label="Следващ период" onClick={() => set({ date: shift(date, period === 'week' ? 7 : 1) })}><ChevronRight size={16} /></Button>
      {data && <span className="muted">{data.period === 'week' ? `${formatCalendarDate(data.from)} – ${formatCalendarDate(data.to)}` : formatCalendarDate(data.from)}</span>}
    </div>
    {report.isPending ? <p role="status">Зареждане на отчета…</p>
      : report.isError ? <Card className="placeholder"><p className="muted">{report.error instanceof EnergyReportError ? report.error.message
        : 'Отчетът не може да се зареди.'}</p></Card>
        : report.data.days.length === 0 ? <Card className="placeholder"><p className="muted">Няма данни за този период.</p></Card>
          : <ReportBody report={report.data} property={property} />}
    {data?.canEdit && <ReportSettings property={property} settings={data.settings} />}
  </section>
}

function ReportBody({ report, property }: { report: EnergyReport; property: Property }) {
  const total = report.totals
  const open = report.days.some(day => !day.closed)
  return <>
    {open && <p className="muted">Текущият ден още не е приключил; стойностите се обновяват на 15 минути и се затварят след полунощ.</p>}
    <div className="report-tiles">
      <Tile icon={Sun} tone="solar" label="Солар произведено" value={kwhText(total.solar)} amount={total.solar} />
      <Tile icon={House} tone="power" label="Консумация" value={kwhText(total.consumption)} amount={total.consumption}
        warning={suspicious(total.checks, 'OutputEnergyToday')} />
      <Tile icon={UtilityPole} tone="grid" label="Внос от мрежата" value={kwhText(total.gridImport)} amount={total.gridImport}
        detail={report.cost.importCost != null ? `Цена ${euro(report.cost.importCost)}` : 'Задай цена на kWh в настройките по-долу.'} />
      <Tile icon={BatteryCharging} tone="battery" label="Батерия" value={`+${kwhText(total.batteryCharged)} / −${kwhText(total.batteryDischarged)}`}
        detail="заредено / разредено" amount={total.batteryCharged.source === 'estimated' ? total.batteryCharged : total.batteryDischarged} />
      <Tile icon={Gauge} tone="solar" label={solarShareLabel} value={total.solarShare != null ? `${Math.round(total.solarShare * 100)}%` : '—'}
        detail="произведено от солар спрямо консумацията" formula={solarShareFormula} />
      <Tile icon={ShieldCheck} tone="target" label={gridIndependenceLabel}
        value={total.gridIndependence != null ? `~${Math.round(total.gridIndependence * 100)}%` : '—'}
        detail="солар и батерия, приблизително" formula={gridIndependenceFormula} />
      <Tile icon={Euro} tone="outdoor" label="Спестено от солар" value={euro(report.cost.solarSavings)}
        detail="приблизително: (консумация − внос) × цена" />
      <Tile icon={Flame} tone="heating" label="Бойлер от излишък" value={total.surplusHours != null ? `${decimal(total.surplusHours)} ч` : '—'}
        detail={total.surplusKwh != null ? `~${decimal(total.surplusKwh)} kWh (мощност × време)${total.surplusSimulated ? ' · симулация' : ''}`
          : total.surplusHours != null ? `без оценка в kWh (мощността на бойлера не е известна)${total.surplusSimulated ? ' · симулация' : ''}`
            : 'Няма правило „Излишък от солар → бойлер“.'} />
    </div>
    {report.period === 'week' && <WeekChart days={report.days} />}
    <Devices day={total} />
    <p className="muted report-computed">Изчислено {formatDateTime(total.computedAt, property.timeZone)}. „Оценка“ означава интегрирана мощност
      за покритото време; броячите на Growatt са измерени.</p>
  </>
}

function WeekChart({ days }: { days: EnergyDay[] }) {
  const rows = days.map(day => ({
    label: `${weekdays[(new Date(`${day.date}T12:00:00Z`).getUTCDay() + 6) % 7]} ${formatCalendarDate(day.date).slice(0, 5)}`,
    solar: day.solar.kwh, consumption: day.consumption.kwh, gridImport: day.gridImport.kwh,
  }))
  return <Card className="report-chart" aria-label="По дни">
    <h2>По дни</h2>
    <div className="report-chart-plot" aria-hidden>
      <ResponsiveContainer width="100%" height={260}>
        <BarChart data={rows} margin={{ top: 8, right: 8, bottom: 0, left: 0 }} barGap={2}>
          <CartesianGrid vertical={false} stroke="#e5eaf0" strokeDasharray="4 4" />
          <XAxis dataKey="label" tickLine={false} axisLine={false} fontSize={12} />
          <YAxis tickLine={false} axisLine={false} fontSize={12} width={40} unit=" kWh" />
          <Tooltip formatter={value => typeof value === 'number' ? `${decimal(value)} kWh` : '—'} cursor={{ fill: '#f2f4f7' }} />
          <Legend />
          {series.map(item => <Bar key={item.key} dataKey={item.key} name={item.name} fill={item.color} radius={[4, 4, 0, 0]} isAnimationActive={false} />)}
        </BarChart>
      </ResponsiveContainer>
    </div>
    <div className="table-scroll"><table className="rules-table report-days">
      <thead><tr><th>Ден</th>{series.map(item => <th key={item.key}>{item.name}</th>)}<th>Бойлер от излишък</th></tr></thead>
      <tbody>{days.map(day => <tr key={day.date}>
        <td>{formatCalendarDate(day.date)}{!day.closed && <small className="muted"> · текущ</small>}</td>
        <td>{kwhText(day.solar)}</td><td>{kwhText(day.consumption)}</td><td>{kwhText(day.gridImport)}</td>
        <td>{day.surplusHours != null ? `${decimal(day.surplusHours)} ч` : '—'}</td>
      </tr>)}</tbody>
    </table></div>
  </Card>
}

function Devices({ day }: { day: EnergyDay }) {
  if (day.devices.length === 0) return null
  return <Card className="report-devices" aria-label="По устройства">
    <h2>По устройства</h2>
    <div className="table-scroll"><table className="rules-table">
      <thead><tr><th>Устройство</th><th>Консумация</th><th>Източник</th></tr></thead>
      <tbody>{[...day.devices].sort((a, b) => (b.energy.kwh ?? -1) - (a.energy.kwh ?? -1)).map(device => <tr key={device.deviceId}>
        <td>{deviceLabel({ name: device.name, provider: device.provider, kind: reportKinds[device.provider] })}</td><td>{kwhText(device.energy)}</td>
        <td>{device.energy.source === 'measured' ? 'измерено' : device.energy.source === 'estimated' ? '' : 'няма данни'} <Marks amount={device.energy} /></td>
      </tr>)}</tbody>
    </table></div>
  </Card>
}

const days = ['Понеделник', 'Вторник', 'Сряда', 'Четвъртък', 'Петък', 'Събота', 'Неделя']

/** Owner and Admin: the grid tariff and when the summaries are sent. */
function ReportSettings({ property, settings }: { property: Property; settings: EnergyReportSettings }) {
  const client = useQueryClient()
  const [draft, setDraft] = useState(settings)
  const [price, setPrice] = useState(settings.gridPricePerKwh != null ? String(settings.gridPricePerKwh) : '')
  const save = useMutation({
    mutationFn: () => energyReportApi.saveSettings(property.id, { ...draft, gridPricePerKwh: price.trim() === '' ? null : Number(price.replace(',', '.')) }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['property', property.id, 'energy-report'] }),
  })
  const update = (patch: Partial<EnergyReportSettings>) => setDraft(current => ({ ...current, ...patch }))
  return <Card className="report-settings" aria-label="Настройки на отчета">
    <h2>Настройки на отчета</h2>
    <div className="rule-fields">
      <label>Цена на kWh от мрежата (€)<Input inputMode="decimal" value={price} placeholder="например 0,25" onChange={event => setPrice(event.target.value)} /></label>
      <p className="muted wide">Една тарифа за всички часове. Цената на вноса и „спестено от солар“ са приблизителни.</p>
      <label className="check"><input type="checkbox" checked={draft.dailyEnabled} onChange={event => update({ dailyEnabled: event.target.checked })} />
        Дневно резюме за вчера</label>
      <label>Час (чч:мм)<Input value={draft.dailyTime} maxLength={5} onChange={event => update({ dailyTime: event.target.value })} /></label>
      <label className="check"><input type="checkbox" checked={draft.weeklyEnabled} onChange={event => update({ weeklyEnabled: event.target.checked })} />
        Седмично резюме за миналата седмица</label>
      <label>Ден<select className="input select-input" value={draft.weeklyDay} onChange={event => update({ weeklyDay: Number(event.target.value) })}>
        {days.map((day, index) => <option key={day} value={index + 1}>{day}</option>)}</select></label>
      <label>Час (чч:мм)<Input value={draft.weeklyTime} maxLength={5} onChange={event => update({ weeklyTime: event.target.value })} /></label>
      <p className="muted wide">Резюметата отиват в камбанката и по включените канали за известия (в браузъра и push), по местно време на имота.</p>
    </div>
    {save.isError && <p className="form-error" role="alert">{save.error instanceof EnergyReportError ? save.error.message : 'Настройките не бяха запазени.'}</p>}
    {save.isSuccess && <p role="status" className="muted">Настройките са запазени.</p>}
    <Button disabled={save.isPending} onClick={() => save.mutate()}>Запази настройките</Button>
  </Card>
}
