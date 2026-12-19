import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter, Route, Routes, useLocation } from 'react-router'
import { afterEach, expect, it, vi } from 'vitest'
import { alertsApi } from '../../shared/alerts'
import { energyReportApi, type EnergyDay, type EnergyReport } from '../../shared/energyReport'
import { notificationLink } from '../alerts/NotificationCenter'
import { EnergyReportPage, localToday } from './EnergyReportPage'
import { ReportSettingsSection } from './ReportSettings'

const property = { id: 1, name: 'Countryside House', timeZone: 'Europe/Sofia' }

const day = (date: string, patch: Partial<EnergyDay> = {}): EnergyDay => ({
  date, start: '2026-11-29T22:00:00Z', end: '2026-11-30T22:00:00Z', closed: true,
  solar: { kwh: 17, source: 'measured', partial: false }, consumption: { kwh: 11, source: 'measured', partial: false },
  gridImport: { kwh: 1.2, source: 'estimated', coverage: 0.98, partial: false }, batteryCharged: { kwh: 4, source: 'estimated', coverage: 1, partial: false },
  batteryDischarged: { kwh: 3.5, source: 'measured', partial: false },
  devices: [{ deviceId: 7, name: 'Boiler', provider: 'ewelink', energy: { kwh: 2, source: 'estimated', coverage: 0.5, partial: true } },
    { deviceId: 9, name: 'Heatpump', provider: 'daikin', energy: { kwh: 6.4, source: 'measured', partial: false } }],
  solarShare: 1, gridIndependence: 0.891, surplusHours: 2.5, surplusKwh: 5, surplusSimulated: true, computedAt: '2026-11-30T22:12:00Z', ...patch,
})

const report = (patch: Partial<EnergyReport> = {}): EnergyReport => ({
  period: 'day', from: '2026-11-30', to: '2026-11-30', days: [day('2026-11-30')], totals: day('2026-11-30'),
  cost: { pricePerKwh: 0.25, currency: 'EUR', importCost: 0.3, solarSavings: 2.45 }, canEdit: true,
  settings: { gridPricePerKwh: 0.25, dailyEnabled: true, dailyTime: '08:00', weeklyEnabled: true, weeklyDay: 1, weeklyTime: '08:00' },
  timeZone: 'Europe/Sofia', ...patch,
})

function Where() {
  const location = useLocation()
  return <output data-testid="location">{location.search}</output>
}

function show(path: string) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[path]}><Routes>
    <Route path="/properties/1/report" element={<><EnergyReportPage property={property} /><Where /></>} />
  </Routes></MemoryRouter></QueryClientProvider>)
}

afterEach(() => vi.restoreAllMocks())

it('shows the day totals with estimate marks, cost, the solar share, the surplus boiler and the devices', async () => {
  const load = vi.spyOn(energyReportApi, 'report').mockResolvedValue(report())
  show('/properties/1/report?date=2026-11-30')
  expect(await screen.findByRole('region', { name: 'Солар произведено' })).toHaveTextContent('17,0 kWh')
  expect(load).toHaveBeenCalledWith(1, 'day', '2026-11-30', expect.anything())
  const grid = screen.getByRole('region', { name: 'Внос от мрежата' })
  expect(grid).toHaveTextContent('~1,2 kWh')
  expect(grid).toHaveTextContent('Цена 0,30 €')
  expect(grid).toHaveTextContent('оценка · 98%')
  const share = screen.getByRole('region', { name: 'Дял на солара' })
  expect(share).toHaveTextContent('100%')
  expect(within(share).getByLabelText('Произведено от солар ÷ консумация, най-много 100 %')).toBeInTheDocument()
  const independence = screen.getByRole('region', { name: 'Без внос от мрежата' })
  expect(independence).toHaveTextContent('~89%')
  expect(within(independence).getByLabelText('(консумация − внос от мрежата) ÷ консумация')).toBeInTheDocument()
  expect(screen.getByRole('region', { name: 'Консумация' })).not.toHaveTextContent('съмнително')
  expect(screen.getByRole('region', { name: 'Спестено от солар' })).toHaveTextContent('2,45 €')
  expect(screen.getByRole('region', { name: 'Бойлер от излишък' })).toHaveTextContent('2,5 ч~5,0 kWh (мощност × време) · симулация')
  const devices = screen.getByRole('region', { name: 'По устройства' })
  const rows = within(devices).getAllByRole('row').slice(1)
  expect(rows[0]).toHaveTextContent('Heatpump · Daikin термопомпа6,4 kWhизмерено')
  expect(rows[1]).toHaveTextContent('Boiler · eWeLink реле~2,0 kWh')
  expect(rows[1]).toHaveTextContent('частични данни')
  expect(screen.getByText('30.11.2026')).toBeInTheDocument()
  expect(document.body).not.toHaveTextContent(/UTC|GMT/)
})

it('switches to the week with a chart and a table by day, and moves between periods', async () => {
  const load = vi.spyOn(energyReportApi, 'report').mockImplementation(async (_, period) => period === 'week'
    ? report({ period: 'week', from: '2026-11-30', to: '2026-12-06', days: [day('2026-11-30'), day('2026-12-01', { closed: false, consumption: { kwh: null, source: 'none', partial: true } })],
      totals: day('2026-11-30', { solar: { kwh: 21, source: 'measured', partial: false } }) })
    : report())
  show('/properties/1/report?date=2026-12-02')
  fireEvent.click(await screen.findByRole('button', { name: 'Седмица' }))
  const chart = await screen.findByRole('region', { name: 'По дни' })
  expect(load).toHaveBeenLastCalledWith(1, 'week', '2026-12-02', expect.anything())
  expect(screen.getByText('30.11.2026 – 06.12.2026')).toBeInTheDocument()
  const rows = within(chart).getAllByRole('row').slice(1)
  expect(rows).toHaveLength(2)
  expect(rows[1]).toHaveTextContent('01.12.2026 · текущ')
  expect(rows[1]).toHaveTextContent('—')
  fireEvent.click(screen.getByRole('button', { name: 'Предишен период' }))
  await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('date=2026-11-25'))
})

it('links to the report settings in Settings, saves them there, and marks the summary notification read', async () => {
  vi.spyOn(energyReportApi, 'report').mockResolvedValue(report({ settings: { ...report().settings, gridPricePerKwh: null } }))
  const save = vi.spyOn(energyReportApi, 'saveSettings').mockResolvedValue(undefined)
  const read = vi.spyOn(alertsApi, 'markRead').mockResolvedValue({ changed: 1 })
  show('/properties/1/report?date=2026-11-30&notification=41')
  await waitFor(() => expect(read).toHaveBeenCalledWith({ ids: [41] }))
  await waitFor(() => expect(screen.getByTestId('location')).not.toHaveTextContent('notification'))
  // The form lives in Settings → Отчет; the report page only links there.
  expect(screen.queryByRole('region', { name: 'Настройки на отчета' })).not.toBeInTheDocument()
  expect(await screen.findByRole('link', { name: /Настройки на отчета/ })).toHaveAttribute('href', '/properties/1/settings#report')

  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(<QueryClientProvider client={client}><MemoryRouter><ReportSettingsSection property={property} /></MemoryRouter></QueryClientProvider>)
  const settings = await screen.findByRole('region', { name: 'Настройки на отчета' })
  fireEvent.change(within(settings).getByLabelText('Цена на kWh от мрежата (€)'), { target: { value: '0,27' } })
  fireEvent.click(within(settings).getByLabelText('Седмично резюме за миналата седмица'))
  fireEvent.click(within(settings).getByRole('button', { name: 'Запази настройките' }))
  await waitFor(() => expect(save).toHaveBeenCalledWith(1, expect.objectContaining({ gridPricePerKwh: 0.27, weeklyEnabled: false, dailyTime: '08:00' })))
})

it('hides the settings from viewers, explains a missing migration, and links summaries to the report', async () => {
  vi.spyOn(energyReportApi, 'report').mockResolvedValue(report({ canEdit: false }))
  const view = show('/properties/1/report?date=2026-11-30')
  await screen.findByRole('region', { name: 'Солар произведено' })
  expect(screen.queryByRole('link', { name: /Настройки на отчета/ })).not.toBeInTheDocument()
  view.unmount()
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const settings = render(<QueryClientProvider client={client}><MemoryRouter><ReportSettingsSection property={property} /></MemoryRouter></QueryClientProvider>)
  expect(await screen.findByText('Само собственик или администратор на имота може да променя настройките на отчета.')).toBeInTheDocument()
  expect(screen.queryByRole('region', { name: 'Настройки на отчета' })).not.toBeInTheDocument()
  settings.unmount()
  expect(notificationLink({ id: 5, propertyId: 1, incidentId: null, link: '/properties/1/report?date=2026-11-30' }, true))
    .toBe('/properties/1/report?date=2026-11-30&notification=5')
  expect(notificationLink({ id: 5, propertyId: 1, incidentId: 8 }, true)).toBe('/properties/1/alerts?incident=8&notification=5')
  expect(localToday('Europe/Sofia', new Date('2026-11-30T22:30:00Z'))).toBe('2026-12-01')
})

it('marks a Growatt output counter that disagrees with the inverter power as suspicious, with both values in the tooltip', async () => {
  const suspicious = day('2026-12-05', { consumption: { kwh: 52.3, source: 'measured', partial: false },
    checks: [{ date: '2026-12-05', deviceId: 2, name: 'Slave', metric: 'OutputEnergyToday', counterKwh: 34.7, integratedKwh: 17.4, coverage: 0.9 }] })
  vi.spyOn(energyReportApi, 'report').mockResolvedValue(report({ from: '2026-12-05', to: '2026-12-05', days: [suspicious], totals: suspicious }))
  show('/properties/1/report?date=2026-12-05')
  const load = await screen.findByRole('region', { name: 'Консумация' })
  const chip = within(load).getByText('съмнително')
  expect(chip.getAttribute('title')).toContain('Slave 05.12.2026: Growatt отчита 34,7 kWh, а мощността му дава ~17,4 kWh')
})

it('says a surplus rule exists but has no energy estimate, and “Няма правило” only without one', async () => {
  const known = day('2026-12-05', { surplusHours: 0, surplusKwh: null, surplusSimulated: true })
  vi.spyOn(energyReportApi, 'report').mockResolvedValue(report({ from: '2026-12-05', to: '2026-12-05', days: [known], totals: known }))
  show('/properties/1/report?date=2026-12-05')
  const surplus = await screen.findByRole('region', { name: 'Бойлер от излишък' })
  expect(surplus).toHaveTextContent('без оценка в kWh')
  expect(surplus).not.toHaveTextContent('Няма правило')
})
