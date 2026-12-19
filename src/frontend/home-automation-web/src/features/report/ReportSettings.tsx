import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Link } from 'react-router'
import { energyReportApi, EnergyReportError, type EnergyReportSettings } from '../../shared/energyReport'
import type { Property } from '../../shared/types'
import { Button, Card, Input } from '../../shared/ui'
import { localCalendarDay } from '../../shared/dates'

const days = ['Понеделник', 'Вторник', 'Сряда', 'Четвъртък', 'Петък', 'Събота', 'Неделя']

/**
 * The report settings in Settings: the stored tariff and summary times come with today's report (no separate read endpoint), so this
 * reads it under the report page's own query key and shares its cache. Only Owner and Admin may change them.
 */
export function ReportSettingsSection({ property }: { property: Property }) {
  const today = localCalendarDay(Date.now(), property.timeZone)
  const report = useQuery({
    queryKey: ['property', property.id, 'energy-report', 'day', today],
    queryFn: ({ signal }) => energyReportApi.report(property.id, 'day', today, signal), retry: false,
  })
  if (report.isPending) return <p role="status">Зареждане на настройките на отчета…</p>
  if (report.isError) return <p className="muted">{report.error instanceof EnergyReportError ? report.error.message
    : 'Настройките на отчета не могат да се заредят.'}</p>
  return <>
    {report.data.canEdit ? <ReportSettings property={property} settings={report.data.settings} />
      : <p className="muted">Само собственик или администратор на имота може да променя настройките на отчета.</p>}
    <p className="muted"><Link className="text-link" to={`/properties/${property.id}/report`}>Към отчета</Link></p>
  </>
}

export function ReportSettings({ property, settings }: { property: Property; settings: EnergyReportSettings }) {
  const client = useQueryClient()
  const [draft, setDraft] = useState(settings)
  const [price, setPrice] = useState(settings.gridPricePerKwh != null ? String(settings.gridPricePerKwh) : '')
  const save = useMutation({
    mutationFn: () => energyReportApi.saveSettings(property.id, { ...draft, gridPricePerKwh: price.trim() === '' ? null : Number(price.replace(',', '.')) }),
    onSuccess: () => client.invalidateQueries({ queryKey: ['property', property.id, 'energy-report'] }),
  })
  const update = (patch: Partial<EnergyReportSettings>) => setDraft(current => ({ ...current, ...patch }))
  return <Card className="report-settings" aria-label="Настройки на отчета">
    <h3>Настройки на отчета</h3>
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
