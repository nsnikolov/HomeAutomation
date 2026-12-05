import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { api } from '../shared/api'
import { formatDateTime } from '../shared/dates'
import { TuyaPanel, tuyaViewKey } from './TuyaPanel'
import { tuyaKind, tuyaSummary } from './tuya/model'
import type { DevicePreferences, TuyaDevice, TuyaState } from '../shared/types'

const property = { id: 1, name: 'Fixture', timeZone: 'Europe/Sofia' }
const timestamp = '2026-11-22T12:00:00Z'

beforeEach(() => {
  localStorage.clear()
  vi.spyOn(api, 'devicePreferences').mockResolvedValue({ order: {}, hidden: [] })
})
afterEach(() => { vi.restoreAllMocks() })

function view() {
  return render(<QueryClientProvider client={new QueryClient()}>
    <TuyaPanel property={property} />
  </QueryClientProvider>)
}

const base: TuyaDevice = {
  id: 'one', name: 'Assigned sensor', model: '', roomId: 12, connectivity: 'online',
  receivedAt: timestamp, quality: 'fresh', specificationsAvailable: true, readings: [],
}

function state(overrides: Partial<TuyaState>): TuyaState {
  return { status: 'connected', manage: true, lastSuccess: timestamp, nextSync: null, providerCode: null, devices: [], unassigned: [], ...overrides }
}

const card = (name: string) => screen.getByRole('heading', { name }).closest('.device-card') as HTMLElement
const row = (name: string) => screen.getByRole('heading', { name }).closest('.tuya-row') as HTMLElement

it('shows the provisioning boundary when the project is unconfigured', async () => {
  vi.spyOn(api, 'tuya').mockResolvedValue(state({ status: 'notConfigured', manage: false, lastSuccess: null }))
  view()
  expect(await screen.findByText(/linked Smart Life account are required/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Refresh discovery' })).not.toBeInTheDocument()
})

it('labels readings in plain language and keeps the Tuya codes in Details', async () => {
  vi.spyOn(api, 'tuya').mockResolvedValue(state({ manage: false, devices: [{ ...base, name: 'Kitchen', model: 'Temperature Humidity Sensor',
    readings: [
      { code: 'va_temperature', metric: 'temperature', unit: '°C', number: 21.5, flag: null, reportedAt: timestamp, quality: 'fresh' },
      { code: 'va_humidity', metric: 'humidity', unit: '%', number: 48, flag: null, reportedAt: timestamp, quality: 'fresh' },
      { code: 'battery_percentage', metric: 'batterySoc', unit: '%', number: 99, flag: null, reportedAt: null, quality: 'missing' },
      { code: 'switch_1', metric: 'switchOn', unit: null, number: null, flag: false, reportedAt: timestamp, quality: 'fresh' },
    ] }] }))
  view()
  const kitchen = await waitFor(() => card('Kitchen'))
  const details = kitchen.querySelector('details')!
  const outside = [...kitchen.childNodes].filter(node => node !== details).map(node => node.textContent).join(' ')
  expect(outside).toMatch(/21[.,]5 °C/)
  expect(outside).toContain('48%')
  expect(outside).toContain('99%')
  expect(outside).toContain('Превключвател: Изкл.')
  for (const code of ['va_temperature', 'va_humidity', 'battery_percentage', 'switch_1']) {
    expect(outside).not.toContain(code)
    expect(details).toHaveTextContent(code)
  }
  expect(outside).not.toContain('Temperature Humidity Sensor')
  expect(outside).not.toMatch(/Cloud snapshot|Last known/)
  expect(details).toHaveTextContent('Temperature Humidity Sensor')
  expect(details).toHaveTextContent('без час на отчитане')
  expect(details.open).toBe(false)
  expect(within(kitchen).getByText(/Температура:/)).toHaveClass('sr-only')
  expect(within(kitchen).queryByRole('button', { name: 'Off' })).not.toBeInTheDocument()
  expect(kitchen.querySelector('.daikin-device-icon')).toHaveAttribute('aria-hidden')
})

it('mutes stale values with an age chip whose tooltip is local time without UTC', async () => {
  vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-11-22T14:05:00Z') })
  try {
    vi.spyOn(api, 'tuya').mockResolvedValue(state({ manage: false, devices: [{ ...base, name: 'Greenhouse', quality: 'stale', readings: [
      { code: 'temp_current', metric: 'temperature', unit: '°C', number: 8.5, flag: null, reportedAt: timestamp, quality: 'stale' },
    ] }] }))
    view()
    const greenhouse = await waitFor(() => card('Greenhouse'))
    expect(greenhouse.querySelector('.tuya-values')).toHaveAttribute('data-stale', 'true')
    const chip = within(greenhouse).getByText('преди 2 ч')
    expect(chip).toHaveAttribute('data-tone', 'warn')
    expect(chip.title).toBe(`Последни данни ${formatDateTime(timestamp, 'Europe/Sofia')}`)
    expect(chip.title).not.toMatch(/UTC|GMT|12:00/)
    const dot = within(greenhouse).getByRole('img', { name: /Остарели данни/ })
    expect(dot.getAttribute('title')).toContain('14:00')
  } finally { vi.useRealTimers() }
})

it('marks a battery below 20% and counts it in the page summary', async () => {
  const battery = (number: number) => [{ code: 'battery_percentage', metric: 'batterySoc' as const, unit: '%', number, flag: null,
    reportedAt: timestamp, quality: 'fresh' as const }]
  vi.spyOn(api, 'tuya').mockResolvedValue(state({ manage: false, devices: [
    { ...base, id: 'low', name: 'Low', readings: battery(15) },
    { ...base, id: 'empty', name: 'Empty', readings: battery(5) },
    { ...base, id: 'full', name: 'Full', readings: battery(80), connectivity: 'offline' },
  ] }))
  view()
  expect(await screen.findByText('2 онлайн · 1 офлайн · 2 със слаба батерия')).toBeInTheDocument()
  expect(within(card('Low')).getByTitle('Слаба батерия: 15%')).toHaveAttribute('data-tone', 'warn')
  expect(within(card('Empty')).getByTitle('Слаба батерия: 5%')).toHaveAttribute('data-tone', 'alarm')
  expect(within(card('Full')).getByTitle('Батерия: 80%')).not.toHaveAttribute('data-tone')
  expect(within(card('Full')).getByText(/^Офлайн от /)).toHaveAttribute('data-tone', 'alarm')
})

it('shows the sync line, a partial-data chip and a stored Компактно | Подробно view', async () => {
  vi.spyOn(api, 'tuya').mockResolvedValue(state({ status: 'partial', nextSync: '2999-01-01T10:56:00Z', devices: [base] }))
  view()
  expect(await screen.findByText(/^Синхронизирано 22\.11\.2026, 14:00/)).toHaveTextContent(/· следваща 01\.01\.2999, 12:56/)
  expect(screen.getByText('Частични данни')).toHaveAttribute('title', 'Some Tuya devices or specifications could not be read.')
  expect(screen.queryByRole('status')).not.toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Refresh discovery' })).toBeDisabled()
  const details = card('Assigned sensor').querySelector('details')!
  expect(details.open).toBe(false)
  fireEvent.click(screen.getByRole('button', { name: 'Подробно' }))
  expect(details.open).toBe(true)
  expect(localStorage.getItem(tuyaViewKey)).toBe('detailed')
})

it('opens the existing history from the История button', async () => {
  vi.spyOn(api, 'tuya').mockResolvedValue(state({ manage: false, devices: [{ ...base, readings: [
    { code: 'temp_current', metric: 'temperature', unit: '°C', number: 21.5, flag: null, reportedAt: timestamp, quality: 'fresh' },
  ] }] }))
  const history = vi.spyOn(api, 'tuyaHistory').mockResolvedValue({ from: timestamp, to: timestamp, pollSeconds: 1800, series: [] })
  view()
  const button = await screen.findByRole('button', { name: 'История' })
  expect(button).toHaveAttribute('aria-expanded', 'false')
  fireEvent.click(button)
  await screen.findByText(/No timestamped temperature/)
  fireEvent.change(screen.getByRole('combobox', { name: 'History period' }), { target: { value: '30d' } })
  await waitFor(() => expect(history).toHaveBeenLastCalledWith(1, 'one', '30d', expect.anything()))
})

it('lists unassigned devices as compact rows with the right state chip', async () => {
  vi.spyOn(api, 'tuya').mockResolvedValue(state({ unassigned: [
    { ...base, id: 'ir', name: 'Smart IR', model: 'Smart IR', roomId: null },
    { ...base, id: 'ac', name: 'Bedroom AC', model: 'Panasonic', roomId: null, specificationsAvailable: false },
    { ...base, id: 'trv', name: 'TRV hall', model: 'Thermostatic Radiator Valve', roomId: null, readings: [
      { code: 'temp_current', metric: 'temperature', unit: '°C', number: 19, flag: null, reportedAt: timestamp, quality: 'fresh' },
      { code: 'battery_percentage', metric: 'batterySoc', unit: '%', number: 12, flag: null, reportedAt: timestamp, quality: 'fresh' },
    ] },
    { ...base, id: 'away', name: 'TRV attic', model: 'TRV', roomId: null, connectivity: 'offline', readings: [
      { code: 'temp_current', metric: 'temperature', unit: '°C', number: 17, flag: null, reportedAt: timestamp, quality: 'stale' },
    ] },
  ] }))
  view()
  await screen.findByRole('heading', { name: 'Unassigned devices' })
  expect(document.querySelectorAll('.tuya-rows > li')).toHaveLength(4)
  expect(document.querySelector('.tuya-rows .device-card')).toBeNull()
  expect(within(row('Smart IR')).getByText('Не се поддържа'))
    .toHaveAttribute('title', 'No supported datapoints were reported in the specification.')
  expect(within(row('Bedroom AC')).getByText('Няма спецификация')).toHaveAttribute('title', 'Device specification is unavailable.')
  const trv = row('TRV hall')
  expect(trv).toHaveTextContent('19 °C')
  expect(within(trv).getByTitle('Слаба батерия: 12%')).toHaveAttribute('data-tone', 'warn')
  expect(trv.querySelectorAll('.daikin-chip:not(.tuya-battery)')).toHaveLength(0)
  const attic = row('TRV attic')
  expect(within(attic).getByText('Офлайн').title).toMatch(/^Устройството е офлайн · последни данни/)
  expect(attic).not.toHaveTextContent('17 °C')
  expect(screen.getAllByRole('button', { name: 'Присвои тук' })).toHaveLength(4)
  expect(tuyaKind({ name: 'Smart IR', model: '', readings: [] })).toBe('remote')
  expect(tuyaKind({ name: 'Living room', model: 'Panasonic', readings: [] })).toBe('airConditioner')
  expect(tuyaKind({ name: 'Hall', model: 'TRV', readings: [] })).toBe('trv')
  expect(tuyaKind({ name: 'Bidon', model: '', readings: [{ code: 'va_temperature', metric: 'temperature', unit: '°C', number: 1,
    flag: null, reportedAt: null, quality: 'fresh' }] })).toBe('sensor')
  expect(tuyaSummary([])).toBe('0 онлайн · 0 офлайн · 0 със слаба батерия')
})

it('hides from the card menu and restores from the hidden section', async () => {
  let saved: DevicePreferences = { order: {}, hidden: [] }
  vi.mocked(api.devicePreferences).mockImplementation(async () => saved)
  const visibility = vi.spyOn(api, 'setTuyaVisibility').mockImplementation(async (_property, id, hidden) => {
    saved = { ...saved, hidden: hidden ? [id] : [] }
  })
  const candidate = { ...base, id: 'two', name: 'Unassigned sensor', roomId: null }
  const provider = vi.spyOn(api, 'tuya').mockResolvedValue(state({ devices: [base], unassigned: [candidate] }))
  const first = view()
  const assigned = await screen.findByRole('heading', { name: 'Assigned devices' })
  const unassigned = await screen.findByRole('heading', { name: 'Unassigned devices' })
  expect(assigned.compareDocumentPosition(unassigned) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  fireEvent.click(await screen.findByRole('button', { name: 'Действия за Assigned sensor' }))
  fireEvent.click(screen.getByRole('menuitem', { name: 'Скрий' }))
  await waitFor(() => expect(visibility).toHaveBeenCalledWith(1, 'one', true))
  await waitFor(() => expect(screen.queryByRole('heading', { name: 'Assigned sensor' })).not.toBeInTheDocument())
  first.unmount()

  provider.mockResolvedValue(state({ devices: [{ ...base, name: 'Rediscovered sensor' }], unassigned: [candidate] }))
  view()
  fireEvent.click(await screen.findByRole('button', { name: 'Покажи скритите (1)' }))
  const hiddenSection = screen.getByRole('heading', { name: 'Hidden devices' }).closest('section')!
  await within(hiddenSection).findByRole('heading', { name: 'Rediscovered sensor' })
  expect(within(hiddenSection).queryByRole('combobox')).not.toBeInTheDocument()
  expect(within(hiddenSection).queryByRole('button', { name: 'Присвои тук' })).not.toBeInTheDocument()
  fireEvent.click(within(hiddenSection).getByRole('button', { name: 'Действия за Rediscovered sensor' }))
  fireEvent.click(screen.getByRole('menuitem', { name: 'Покажи отново' }))
  await waitFor(() => expect(visibility).toHaveBeenLastCalledWith(1, 'one', false))
  expect(await screen.findByRole('heading', { name: 'Assigned devices' })).toBeInTheDocument()
  expect(screen.queryByRole('heading', { name: 'Hidden devices' })).not.toBeInTheDocument()
})

it('hides an unassigned row from its menu', async () => {
  const visibility = vi.spyOn(api, 'setTuyaVisibility').mockResolvedValue(undefined)
  vi.spyOn(api, 'tuya').mockResolvedValue(state({ unassigned: [{ ...base, id: 'two', name: 'Unassigned sensor', roomId: null }] }))
  view()
  fireEvent.click(await screen.findByRole('button', { name: 'Действия за Unassigned sensor' }))
  fireEvent.click(screen.getByRole('menuitem', { name: 'Скрий' }))
  await waitFor(() => expect(visibility).toHaveBeenCalledWith(1, 'two', true))
})

it('offers Присвои тук only on unassigned rows and no inline room controls', async () => {
  const provider = vi.spyOn(api, 'tuya').mockResolvedValue(state({ devices: [base],
    unassigned: [{ ...base, id: 'two', name: 'Unassigned sensor', roomId: null }] }))
  const rooms = vi.spyOn(api, 'rooms')
  const assign = vi.spyOn(api, 'assignTuya').mockResolvedValue(undefined)
  view()
  const button = await screen.findByRole('button', { name: 'Присвои тук' })
  expect(screen.getAllByRole('button', { name: 'Присвои тук' })).toHaveLength(1)
  expect(row('Unassigned sensor')).toContainElement(button)
  expect(screen.queryByRole('combobox')).not.toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Save room' })).not.toBeInTheDocument()
  expect(rooms).not.toHaveBeenCalled()
  const reads = provider.mock.calls.length
  fireEvent.click(button)
  await waitFor(() => expect(assign).toHaveBeenCalledExactlyOnceWith(1, 'two', null))
  await waitFor(() => expect(provider.mock.calls.length).toBeGreaterThan(reads))
})

it('does not offer Присвои тук to a viewer', async () => {
  vi.spyOn(api, 'tuya').mockResolvedValue(state({ manage: false, unassigned: [{ ...base, id: 'two', name: 'Unassigned sensor', roomId: null }] }))
  view()
  expect(await screen.findByRole('heading', { name: 'Unassigned sensor' })).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Присвои тук' })).not.toBeInTheDocument()
})
