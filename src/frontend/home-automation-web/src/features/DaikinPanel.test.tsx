import type { ReactNode } from 'react'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { DaikinDeviceCard, DaikinPanel } from './DaikinPanel'
import type { DaikinDevice, DaikinOutcome, HeatPumpEnergyView } from '../shared/types'
import { energySummary, intervalLabel, missingHeatNote } from './daikin/energy'
import { api, ApiError } from '../shared/api'
import { daikinSummary, daikinViewKey, fanChoices, fanCurrent, statusTone, summaryText } from './daikin/model'

// Every test mocks the command layer; nothing here can reach ONECTA or a device.
const device: DaikinDevice = {
  id: 'fixture', name: 'Upstairs', model: 'dx4', roomId: null, connectivity: 'online', quality: 'fresh',
  observedAt: '2026-11-21T12:00:00Z', sourceAt: '2026-11-21T12:00:00Z', power: 'on', mode: 'heating',
  indoor: 18, target: 16, outdoor: -5, humidity: null, fan: null, fanMode: null, fault: null, command: null,
  equipment: 'airConditioner', water: null,
  controls: { power: ['on', 'off'], modes: ['heating', 'cooling'], temperature: { min: 16, max: 24, step: 0.5 }, fan: null },
}
const property = { id: 1, name: 'Property', timeZone: 'Europe/Sofia' }
const outcome = (patch: Partial<DaikinOutcome>): DaikinOutcome =>
  ({ id: 'cmd', operation: 'power', value: 'off', status: 'awaitingConfirmation', updatedAt: device.observedAt, ...patch })

function wrap(node: ReactNode) {
  return <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>{node}</QueryClientProvider>
}
function view(unit: DaikinDevice, writes = true) {
  return render(wrap(<DaikinDeviceCard device={unit} property={property} writes={writes} />))
}
const power = () => screen.getByRole('button', { name: 'Захранване' })
const raise = () => screen.getByRole('button', { name: 'Увеличи целевата температура' })
const lower = () => screen.getByRole('button', { name: 'Намали целевата температура' })
const target = () => within(screen.getByRole('group', { name: 'Целева температура' })).getByRole('status')
let command: ReturnType<typeof vi.spyOn>

beforeEach(() => {
  command = vi.spyOn(api, 'commandDaikin').mockRejectedValue(new Error('unexpected command in test'))
  vi.spyOn(api, 'daikin').mockResolvedValue({ status: 'connected', lastSuccess: null, manage: false, writes: true, devices: [], unassigned: [] })
})
afterEach(() => {
  vi.useRealTimers()
  vi.restoreAllMocks()
  localStorage.clear()
})

describe('card header and power', () => {
  it('shows one power toggle that reflects the reported state', () => {
    const { rerender } = view(device)
    expect(power()).toHaveAttribute('aria-pressed', 'true')
    expect(power()).toHaveAttribute('title', 'Изключи')
    expect(screen.queryByRole('button', { name: 'On' })).not.toBeInTheDocument()
    rerender(wrap(<DaikinDeviceCard device={{ ...device, power: 'off' }} property={property} writes />))
    expect(power()).toHaveAttribute('aria-pressed', 'false')
    expect(power()).toHaveAttribute('title', 'Включи')
    expect(screen.getByRole('heading', { name: 'Upstairs' }).closest('.daikin-card')).toHaveAttribute('data-power', 'off')
    expect(screen.getByText('18 °C')).toBeInTheDocument()
  })

  it('sends the explicit opposite state, shows a spinner and locks only while it is in flight', async () => {
    let resolve!: (value: DaikinOutcome) => void
    command.mockImplementation(() => new Promise(done => { resolve = done }))
    view(device)
    fireEvent.click(power())
    fireEvent.click(power())
    await waitFor(() => expect(command).toHaveBeenCalledExactlyOnceWith(1, 'fixture', 'power', 'off', undefined))
    await waitFor(() => expect(power()).toHaveAttribute('aria-busy', 'true'))
    expect(power()).toBeDisabled()
    expect(power().querySelector('.daikin-spinner')).toBeInTheDocument()
    await act(async () => resolve(outcome({ id: 'p1' })))
    expect(await screen.findByText('Чака потвърждение: изкл.')).toBeInTheDocument()
    expect(power()).toBeDisabled()
    // An accepted power command leaves the independent controls usable.
    expect(raise()).toBeEnabled()
  })

  it('uses a status dot with the model and last data time instead of status text', () => {
    view({ ...device, quality: 'stale' })
    const dot = screen.getByRole('img', { name: /Остарели данни · dx4 · Последни данни: / })
    expect(dot).toHaveAttribute('data-tone', 'stale')
    expect(screen.queryByText(/Online · Fresh/)).not.toBeInTheDocument()
    expect(statusTone({ connectivity: 'online', quality: 'fresh' })).toBe('ok')
    expect(statusTone({ connectivity: 'offline', quality: 'fresh' })).toBe('offline')
    expect(statusTone({ connectivity: 'unknown', quality: 'fresh' })).toBe('stale')
  })

  it('shows a lock instead of the old write banner and keeps every control disabled in read-only mode', () => {
    view(device, false)
    expect(screen.getByRole('img', { name: /Само наблюдение: ръчният запис е изключен/ })).toBeInTheDocument()
    expect(screen.queryByText(/Manual writes enabled/)).not.toBeInTheDocument()
    expect(power()).toBeDisabled()
    expect(raise()).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Режим: Отопление' })).toBeDisabled()
  })

  it('shows no write notice when writes are enabled', () => {
    view(device)
    expect(screen.queryByRole('img', { name: /Само наблюдение/ })).not.toBeInTheDocument()
    expect(screen.queryByText(/reachability/)).not.toBeInTheDocument()
  })
})

describe('target stepper', () => {
  it('stages within min/max, describes the range, and sends only on ✓', async () => {
    command.mockResolvedValue(outcome({ id: 't1', operation: 'temperature', value: '17', status: 'uncertain' }))
    view(device)
    expect(target()).toHaveTextContent('16.0 °C')
    expect(screen.getByRole('group', { name: 'Целева температура' })).toHaveAccessibleDescription('Диапазон 16 °C–24 °C, стъпка 0.5 °C')
    expect(screen.queryByText(/Target controls/)).not.toBeInTheDocument()
    expect(lower()).toBeDisabled()
    expect(screen.queryByRole('button', { name: /Приложи/ })).not.toBeInTheDocument()
    fireEvent.click(raise())
    fireEvent.click(raise())
    expect(target()).toHaveTextContent('17.0 °C')
    expect(command).not.toHaveBeenCalled()
    const apply = screen.getByRole('button', { name: 'Приложи 17.0 °C' })
    fireEvent.click(apply)
    fireEvent.click(apply)
    await waitFor(() => expect(command).toHaveBeenCalledWith(1, 'fixture', 'temperature', '17', 'heating'))
    expect(command).toHaveBeenCalledTimes(1)
    expect(await screen.findByText(/Неясен резултат: 17.0 °C/)).toBeInTheDocument()
    expect(target()).toHaveTextContent('16.0 °C')
  })

  it('cancels a staged value with ✕ without sending', () => {
    view(device)
    fireEvent.click(raise())
    fireEvent.click(screen.getByRole('button', { name: 'Откажи промяната' }))
    expect(target()).toHaveTextContent('16.0 °C')
    expect(screen.queryByRole('button', { name: /Приложи/ })).not.toBeInTheDocument()
    expect(command).not.toHaveBeenCalled()
  })

  it.each([['dx23', 30], ['dx4', 31]] as const)('stops at the %s heating limit from capabilities', (model, max) => {
    view({ ...device, model, target: max - 0.5, controls: { ...device.controls, temperature: { min: 10, max, step: 0.5 } } })
    expect(raise()).toBeEnabled()
    fireEvent.click(raise())
    expect(target()).toHaveTextContent(`${max}.0 °C`)
    expect(raise()).toBeDisabled()
    expect(lower()).toBeEnabled()
    expect(screen.getByRole('button', { name: `Приложи ${max}.0 °C` })).toBeEnabled()
  })

  it('shows the target without buttons when the mode has no writable range', () => {
    view({ ...device, controls: { ...device.controls, temperature: null } })
    expect(target()).toHaveTextContent('16.0 °C')
    expect(screen.queryByRole('button', { name: 'Увеличи целевата температура' })).not.toBeInTheDocument()
  })
})

describe('mode and fan menus', () => {
  it('lists only advertised modes and sends nothing until a different mode is chosen', async () => {
    command.mockResolvedValue(outcome({ id: 'm1', operation: 'mode', value: 'cooling' }))
    view(device)
    const trigger = screen.getByRole('button', { name: 'Режим: Отопление' })
    fireEvent.click(trigger)
    const menu = screen.getByRole('menu', { name: 'Режим' })
    expect(within(menu).getAllByRole('menuitemradio').map(item => item.textContent)).toEqual(['Отопление', 'Охлаждане'])
    expect(within(menu).getByRole('menuitemradio', { name: 'Отопление' })).toHaveAttribute('aria-checked', 'true')
    expect(within(menu).getByRole('menuitemradio', { name: 'Отопление' })).toHaveFocus()
    expect(command).not.toHaveBeenCalled()
    fireEvent.keyDown(menu, { key: 'ArrowDown' })
    expect(within(menu).getByRole('menuitemradio', { name: 'Охлаждане' })).toHaveFocus()
    fireEvent.keyDown(menu, { key: 'Escape' })
    expect(screen.queryByRole('menu')).not.toBeInTheDocument()
    expect(trigger).toHaveFocus()
    expect(command).not.toHaveBeenCalled()

    fireEvent.click(trigger)
    fireEvent.click(screen.getByRole('menuitemradio', { name: 'Отопление' }))
    expect(command).not.toHaveBeenCalled()
    fireEvent.keyDown(trigger, { key: 'ArrowDown' })
    fireEvent.click(screen.getByRole('menuitemradio', { name: 'Охлаждане' }))
    await waitFor(() => expect(command).toHaveBeenCalledExactlyOnceWith(1, 'fixture', 'mode', 'cooling', undefined))
  })

  it('offers advertised fixed speeds in fixed mode and sends the chosen one with the reviewed mode', async () => {
    command.mockResolvedValue(outcome({ id: 'f1', operation: 'fan', value: '4' }))
    view({ ...device, fanMode: 'fixed', fan: 2, controls: { ...device.controls, fan: { min: 1, max: 5, step: 1 } } })
    const trigger = screen.getByRole('button', { name: 'Вентилатор: Фиксирана 2' })
    expect(screen.queryByRole('spinbutton')).not.toBeInTheDocument()
    expect(screen.queryByText(/Set fixed fan speed/)).not.toBeInTheDocument()
    fireEvent.click(trigger)
    const items = within(screen.getByRole('menu', { name: 'Вентилатор' })).getAllByRole('menuitemradio')
    expect(items.map(item => item.textContent)).toEqual(['Фиксирана 1', 'Фиксирана 2', 'Фиксирана 3', 'Фиксирана 4', 'Фиксирана 5'])
    expect(items[1]).toHaveAttribute('aria-checked', 'true')
    expect(items[3].querySelectorAll('[data-filled]')).toHaveLength(4)
    expect(command).not.toHaveBeenCalled()
    fireEvent.click(items[3])
    await waitFor(() => expect(command).toHaveBeenCalledExactlyOnceWith(1, 'fixture', 'fan', '4', 'heating'))
  })

  const quiet: DaikinDevice = { ...device, name: 'Bedroom', fanMode: 'quiet', fan: null,
    controls: { ...device.controls, fan: { min: 1, max: 5, step: 1 }, fanModes: ['auto', 'quiet', 'fixed'] } }

  it('lists Авто, Тихо and every fixed speed in one menu and sends only on an explicit different choice', async () => {
    command.mockResolvedValue(outcome({ id: 'fm', operation: 'fanMode', value: 'auto' }))
    view(quiet)
    fireEvent.click(screen.getByRole('button', { name: 'Вентилатор: Тихо' }))
    const items = within(screen.getByRole('menu', { name: 'Вентилатор' })).getAllByRole('menuitemradio')
    expect(items.map(item => item.textContent)).toEqual(['Авто', 'Тихо', 'Фиксирана 1', 'Фиксирана 2', 'Фиксирана 3', 'Фиксирана 4', 'Фиксирана 5'])
    expect(items[1]).toHaveAttribute('aria-checked', 'true')
    expect(screen.getByRole('menuitemradio', { name: 'Тихо' })).toHaveFocus()
    fireEvent.click(items[1])
    expect(command).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'Вентилатор: Тихо' }))
    fireEvent.click(screen.getByRole('menuitemradio', { name: 'Авто' }))
    await waitFor(() => expect(command).toHaveBeenCalledExactlyOnceWith(1, 'fixture', 'fanMode', 'auto', 'heating'))
    expect(screen.queryByText(/само фиксирана скорост/)).not.toBeInTheDocument()
  })

  it('sends a fixed speed chosen from Тихо as one request for the server to sequence', async () => {
    command.mockResolvedValue(outcome({ id: 'f3', operation: 'fan', value: '3' }))
    view(quiet)
    fireEvent.click(screen.getByRole('button', { name: 'Вентилатор: Тихо' }))
    fireEvent.click(screen.getByRole('menuitemradio', { name: 'Фиксирана 3' }))
    await waitFor(() => expect(command).toHaveBeenCalledExactlyOnceWith(1, 'fixture', 'fan', '3', 'heating'))
  })

  it('offers only the fan settings the unit advertises', () => {
    view({ ...quiet, fanMode: 'auto', controls: { ...quiet.controls, fanModes: ['auto', 'fixed'] } })
    fireEvent.click(screen.getByRole('button', { name: 'Вентилатор: Авто' }))
    expect(within(screen.getByRole('menu')).getAllByRole('menuitemradio').map(item => item.textContent))
      .toEqual(['Авто', 'Фиксирана 1', 'Фиксирана 2', 'Фиксирана 3', 'Фиксирана 4', 'Фиксирана 5'])
    expect(fanChoices({ fanMode: 'quiet', controls: { ...device.controls, fanModes: ['auto', 'quiet'] } }).map(item => item.value))
      .toEqual(['auto', 'quiet'])
    expect(fanCurrent({ fanMode: 'auto', fan: null, controls: device.controls })).toMatchObject({ label: 'Авто', kind: 'auto' })
  })

  it('keeps a plain label only when the fan cannot be changed', () => {
    const { unmount } = view(quiet, false)
    expect(screen.queryByRole('button', { name: /Вентилатор/ })).not.toBeInTheDocument()
    expect(screen.getByText('Тихо').closest('.daikin-static')).toHaveAttribute('title', expect.stringContaining('ръчният запис е изключен'))
    unmount()
    // An older API response without fan modes cannot switch a Quiet unit.
    view({ ...quiet, controls: { ...quiet.controls, fanModes: undefined } })
    expect(screen.getByText('Тихо').closest('.daikin-static')).toHaveAttribute('title', 'Устройството не позволява смяна на вентилатора в текущия режим.')
  })

  it('explains a speed that failed after the switch to fixed and keeps the fan locked while the switch is read back', () => {
    const switched = outcome({ id: 'm1', operation: 'fanMode', value: 'fixed', updatedAt: '2026-11-21T12:00:01Z' })
    const failed = outcome({ id: 'f1', operation: 'fan', value: '3', status: 'failed', updatedAt: '2026-11-21T12:00:02Z' })
    view({ ...quiet, command: failed, openCommands: [switched] })
    const alert = screen.getByRole('alert')
    expect(alert).toHaveTextContent('Вентилаторът мина на фиксиран режим, но скорост 3 не е зададена.')
    expect(within(alert).getByRole('button', { name: 'Опитай пак' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Вентилатор: Тихо' })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Вентилатор: Тихо' })).toHaveAttribute('aria-busy', 'true')
    expect(power()).toBeEnabled()
    expect(screen.getByRole('button', { name: 'Режим: Отопление' })).toBeDisabled()
  })

  it('blocks every write while an earlier command is uncertain', () => {
    view({ ...device, command: outcome({ id: 'last', operation: 'mode', value: 'heating', status: 'confirmed' }),
      openCommands: [outcome({ id: 'old', status: 'uncertain' })] })
    expect(screen.getByRole('button', { name: 'Режим: Отопление' })).toBeDisabled()
    expect(raise()).toBeDisabled()
    expect(power()).toBeDisabled()
    expect(screen.getByText(/Неясен резултат: изкл\./)).toBeInTheDocument()
  })

  it('keeps temperature locked while a mode change awaits confirmation', () => {
    const mode = outcome({ id: 'm', operation: 'mode', value: 'cooling' })
    view({ ...device, command: mode, openCommands: [mode] })
    expect(raise()).toBeDisabled()
    expect(power()).toBeEnabled()
    expect(screen.getByRole('button', { name: 'Режим: Отопление' })).toHaveAttribute('aria-busy', 'true')
  })
})

describe('command feedback', () => {
  it('shows a short error with “Опитай пак” and retries the same command', async () => {
    command.mockRejectedValueOnce(new ApiError(409, 'modeChanged')).mockResolvedValueOnce(outcome({ id: 'p2' }))
    view(device)
    fireEvent.click(power())
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Режимът се промени. Прегледай и опитай пак.')
    expect(alert).toHaveAttribute('title', expect.stringContaining('modeChanged'))
    fireEvent.click(within(alert).getByRole('button', { name: 'Опитай пак' }))
    await waitFor(() => expect(command).toHaveBeenCalledTimes(2))
    expect(command).toHaveBeenLastCalledWith(1, 'fixture', 'power', 'off', undefined)
    await waitFor(() => expect(screen.queryByRole('alert')).not.toBeInTheDocument())
  })

  it('shows a rejected outcome with retry and lets it be dismissed', () => {
    view({ ...device, command: outcome({ id: 'bad', operation: 'temperature', value: '20', status: 'failed' }) })
    const alert = screen.getByRole('alert')
    expect(alert).toHaveTextContent('ONECTA отказа командата.')
    expect(within(alert).getByRole('button', { name: 'Опитай пак' })).toBeEnabled()
    fireEvent.click(within(alert).getByRole('button', { name: 'Скрий съобщението' }))
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })

  it('flashes a confirmation briefly instead of keeping the confirmed text on the card', () => {
    vi.useFakeTimers()
    const waiting = outcome({ id: 'c1', operation: 'temperature', value: '17' })
    const { rerender } = view({ ...device, command: waiting, openCommands: [waiting] })
    expect(screen.getByText('Чака потвърждение: 17.0 °C')).toBeInTheDocument()
    rerender(wrap(<DaikinDeviceCard device={{ ...device, target: 17, command: { ...waiting, status: 'confirmed' }, openCommands: [] }}
      property={property} writes />))
    expect(screen.getByText('Потвърдено')).toBeInTheDocument()
    act(() => { vi.advanceTimersByTime(4000) })
    expect(screen.queryByText('Потвърдено')).not.toBeInTheDocument()
    expect(screen.queryByText(/Device state confirmed/)).not.toBeInTheDocument()
  })

  it('does not flash an old confirmation on first render', () => {
    view({ ...device, command: outcome({ status: 'confirmed' }) })
    expect(screen.queryByText('Потвърдено')).not.toBeInTheDocument()
  })
})

describe('heat pump', () => {
  const heatPump: DaikinDevice = { ...device, name: 'Altherma', equipment: 'heatPump', fanMode: 'auto',
    controls: { power: [], modes: [], temperature: null, fan: null },
    water: { leaving: 41, target: 38, targetRange: { min: 25, max: 55, step: 1 }, controlMode: 'leavingWaterTemperature',
      setpointMode: 'fixed', warning: false, emergency: true, providerUnit: 'C', targetAdvertisedWritable: true } }

  it('is a monitoring-only card without any controls, even when AC writes are enabled', () => {
    const { container } = view(heatPump, true)
    const card = container.querySelector('.daikin-heatpump') as HTMLElement
    expect(within(card).getByText('Само наблюдение')).toBeInTheDocument()
    expect(within(card).getByText('41 °C')).toBeInTheDocument()
    expect(within(card).getByText('38 °C')).toBeInTheDocument()
    expect(within(card).getByText('Предупреждение: OK')).toHaveAttribute('data-tone', 'ok')
    expect(within(card).getByText('Авария: активна')).toHaveAttribute('data-tone', 'alarm')
    expect(within(card).getAllByRole('button').map(button => button.textContent)).toEqual(['Show water history', 'Консумация'])
    expect(within(card).queryByRole('group', { name: 'Целева температура' })).not.toBeInTheDocument()
    expect(within(card).getByText('Управление на отоплението').closest('details')).not.toHaveAttribute('open')
  })
})

describe('page', () => {
  const units = [
    { ...device, id: 'a', name: 'Living', indoor: 20 },
    { ...device, id: 'b', name: 'Bedroom', power: 'off', indoor: 17, fanMode: 'quiet' },
    { ...device, id: 'c', name: 'Altherma', equipment: 'heatPump' as const, indoor: null, power: 'on' },
  ]

  it('summarizes air conditioners only', () => {
    const summary = daikinSummary(units)!
    expect(summary).toEqual({ on: 1, total: 2, average: 18.5 })
    expect(summaryText(summary)).toBe('1 от 2 включени · средно вътре 18.5 °C')
    expect(daikinSummary([])).toBeNull()
  })

  it('shows the summary and a stored Compact | Detailed toggle that opens every card’s details', async () => {
    vi.mocked(api.daikin).mockResolvedValue({ status: 'connected', lastSuccess: '2026-11-21T12:00:00Z', manage: false, writes: true,
      devices: units, unassigned: [] })
    vi.spyOn(api, 'devicePreferences').mockResolvedValue({ order: {}, hidden: [] })
    const { unmount } = render(wrap(<MemoryRouter><DaikinPanel property={property} /></MemoryRouter>))
    expect(await screen.findByText('1 от 2 включени · средно вътре 18.5 °C')).toBeInTheDocument()
    expect(screen.getByText(/Last synchronized/)).toBeInTheDocument()
    const toggle = screen.getByRole('group', { name: 'Изглед на картите' })
    expect(within(toggle).getByRole('button', { name: 'Компактно' })).toHaveAttribute('aria-pressed', 'true')
    const details = () => Array.from(document.querySelectorAll('details.daikin-details'))
    expect(details()).toHaveLength(3)
    expect(details().every(item => !item.hasAttribute('open'))).toBe(true)
    fireEvent.click(within(toggle).getByRole('button', { name: 'Подробно' }))
    expect(details().every(item => item.hasAttribute('open'))).toBe(true)
    expect(localStorage.getItem(daikinViewKey)).toBe('detailed')
    unmount()
    render(wrap(<MemoryRouter><DaikinPanel property={property} /></MemoryRouter>))
    expect(await screen.findByRole('button', { name: 'Подробно' })).toHaveAttribute('aria-pressed', 'true')
    expect(document.querySelector('.daikin-grid')).toBeInTheDocument()
    expect(command).not.toHaveBeenCalled()
  })
})

describe('heat-pump consumption', () => {
  const heatPump: DaikinDevice = { ...device, id: 'altherma', name: 'Altherma', equipment: 'heatPump',
    controls: { power: [], modes: [], temperature: null, fan: null },
    water: { leaving: 41, target: 38, targetRange: null, controlMode: null, setpointMode: null, warning: false, emergency: false,
      providerUnit: 'C', targetAdvertisedWritable: false } }
  const point = (localStart: string, localEnd: string, electricalKwh: number, patch = {}) => ({ localStart, localEnd,
    startUtc: localStart + 'Z', endUtc: localEnd + 'Z', electricalKwh, heatKwh: null, cop: null, preliminary: false, ...patch })
  const energy = (resolution: HeatPumpEnergyView['resolution'], points: HeatPumpEnergyView['points'], patch: Partial<HeatPumpEnergyView> = {}): HeatPumpEnergyView => ({
    resolution, timeZone: 'Europe/Sofia', from: '2026-11-24', to: '2026-11-30', heatAvailable: false, points, sourceAt: null,
    totals: { electricalKwh: points.reduce((sum, item) => sum + (item.electricalKwh ?? 0), 0), heatKwh: null, cop: null,
      preliminary: points.some(item => item.preliminary) }, ...patch })
  const days = energy('day', [point('2026-11-29T00:00:00', '2026-11-30T00:00:00', 12.5),
    point('2026-11-30T00:00:00', '2026-12-01T00:00:00', 3.25, { preliminary: true })])
  const weeks = energy('week', [point('2026-11-23T00:00:00', '2026-11-30T00:00:00', 80.5)])

  it('opens a read-only popup and switches between 2 часа, Ден and Седмица', async () => {
    const read = vi.spyOn(api, 'daikinHeatPumpEnergy').mockImplementation(async (_id, _device, resolution) =>
      resolution === 'week' ? weeks : resolution === '2h' ? energy('2h', [point('2026-11-30T14:00:00', '2026-11-30T16:00:00', 0.4)]) : days)
    view(heatPump)
    fireEvent.click(screen.getByRole('button', { name: 'Консумация' }))
    const dialog = await screen.findByRole('dialog', { name: 'Консумация · Altherma' })
    const table = await within(dialog).findByRole('table', { name: 'Консумация по интервали' })
    expect(within(table).getByText('Sun 29.11').closest('tr')).toHaveTextContent('12.5 kWh')
    expect(within(table).getByText('Mon 30.11').closest('tr')).toHaveTextContent('Предварителна стойност')
    expect(within(dialog).getByText(missingHeatNote)).toBeInTheDocument()
    expect(within(dialog).queryByText(/COP/)).not.toBeInTheDocument()
    expect(read).toHaveBeenLastCalledWith(1, 'altherma', 'day', { raw: true }, expect.anything())

    fireEvent.click(within(dialog).getByRole('button', { name: 'Седмица' }))
    expect(await within(dialog).findByText('23–29.11')).toBeInTheDocument()
    expect(within(dialog).getByText('Ток 80.5 kWh')).toBeInTheDocument()
    fireEvent.click(within(dialog).getByRole('button', { name: '2 часа' }))
    expect(await within(dialog).findByText('30.11, 14:00–16:00')).toBeInTheDocument()
    expect(read.mock.calls.map(call => call[2])).toEqual(['day', 'week', '2h'])

    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(command).not.toHaveBeenCalled()
  })

  it('shows heat and COP only when a heat series exists', async () => {
    vi.spyOn(api, 'daikinHeatPumpEnergy').mockResolvedValue(energy('day',
      [point('2026-11-29T00:00:00', '2026-11-30T00:00:00', 10, { heatKwh: 32, cop: 3.2 })],
      { heatAvailable: true, totals: { electricalKwh: 10, heatKwh: 32, cop: 3.2, preliminary: false } }))
    view(heatPump)
    fireEvent.click(screen.getByRole('button', { name: 'Консумация' }))
    const dialog = await screen.findByRole('dialog')
    expect(await within(dialog).findByText(/Среден COP 3.20/)).toBeInTheDocument()
    expect(within(dialog).queryByText(missingHeatNote)).not.toBeInTheDocument()
    expect(within(dialog).getByRole('table')).toHaveTextContent('32 kWh')
  })

  it('summarizes today, yesterday and seven days in the detailed view', async () => {
    vi.spyOn(api, 'daikinHeatPumpEnergy').mockResolvedValue(days)
    render(wrap(<DaikinDeviceCard device={heatPump} property={property} writes detailed />))
    expect(await screen.findByText('днес 3.25 kWh · вчера 12.5 kWh · 7 дни 15.75 kWh')).toBeInTheDocument()
    expect(energySummary(days)).toBe('днес 3.25 kWh · вчера 12.5 kWh · 7 дни 15.75 kWh')
    expect(intervalLabel({ localStart: '2026-11-30T22:00:00', localEnd: '2026-12-01T00:00:00' }, '2h')).toBe('30.11, 22:00–00:00')
    expect(intervalLabel({ localStart: '2026-11-30T00:00:00', localEnd: '2026-12-07T00:00:00' }, 'week')).toBe('30.11 – 06.12')
  })
})

describe('reading source', () => {
  it('names the local LAN source with its age and explains a cloud fallback in the tooltip', () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-11-21T12:00:20Z'))
    const { rerender } = view({ ...device, readingSource: 'local', readingAt: '2026-11-21T12:00:00Z',
      readingNote: 'Чете се директно от климатика в локалната мрежа.' })
    const local = screen.getByText('Локално · преди 20 s')
    expect(local).toHaveAttribute('data-source', 'local')
    expect(local.getAttribute('title')).toContain('Локален източник (LAN)')
    expect(local.getAttribute('title')).toContain('21.11.2026, 14:00')

    vi.setSystemTime(new Date('2026-11-21T12:06:00Z'))
    rerender(wrap(<DaikinDeviceCard device={{ ...device, readingSource: 'cloud', readingAt: '2026-11-21T12:00:00Z',
      readingNote: 'Локалната връзка не е достъпна.' }} property={property} writes />))
    const cloud = screen.getByText('Облак · преди 6 мин')
    expect(cloud).toHaveAttribute('data-source', 'cloud')
    expect(cloud.getAttribute('title')).toContain('Облак ONECTA · Локалната връзка не е достъпна.')
    // A device without a local source still says where its values came from, and its controls stay as before.
    rerender(wrap(<DaikinDeviceCard device={device} property={property} writes />))
    expect(screen.getByText(/^Облак · преди/)).toBeInTheDocument()
    expect(power()).toBeEnabled()
  })
})

describe('offline unit', () => {
  it('mutes the values, shows a red dot and “Офлайн от <time>”, and dates the last confirmed command in Детайли', () => {
    vi.useFakeTimers({ toFake: ['Date'] })
    vi.setSystemTime(new Date('2026-11-21T12:05:00Z'))
    const { container } = render(wrap(<DaikinDeviceCard device={{ ...device, connectivity: 'offline', quality: 'stale',
      offlineSince: '2026-11-21T09:30:00Z',
      command: outcome({ id: 'old', operation: 'temperature', value: '17', status: 'confirmed', updatedAt: '2026-11-19T08:00:00Z' }) }}
      property={property} writes detailed />))
    expect(screen.getByRole('img', { name: /^Офлайн/ })).toBeInTheDocument()
    expect(screen.getByText('Офлайн от 11:30')).toHaveAttribute('data-tone', 'alarm')
    expect(screen.queryByText(/^Облак · преди/)).toBeNull()
    expect(container.querySelector('.daikin-values')).toHaveAttribute('data-stale')
    const history = screen.getByRole('list', { name: 'Последни команди' })
    expect(history).toHaveTextContent('19.11.2026, 10:00')
  })

  it('keeps every control of an offline unit disabled and sends nothing', () => {
    view({ ...device, connectivity: 'offline', quality: 'stale', offlineSince: '2026-11-21T09:30:00Z', fanMode: 'quiet',
      controls: { ...device.controls, fan: { min: 1, max: 5, step: 1 }, fanModes: ['auto', 'quiet', 'fixed'] } })
    expect(power()).toBeDisabled()
    expect(power()).toHaveAttribute('title', 'Устройството е офлайн: командите са недостъпни')
    expect(raise()).toBeDisabled()
    expect(lower()).toBeDisabled()
    expect(screen.getByRole('button', { name: /^Режим/ })).toBeDisabled()
    expect(screen.getByRole('button', { name: 'Вентилатор: Тихо' })).toBeDisabled()
    fireEvent.click(power())
    fireEvent.click(raise())
    expect(command).not.toHaveBeenCalled()
  })
})
