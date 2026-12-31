import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../shared/api'
import type { DeviceEnergyDay, EwelinkDevice, EwelinkState } from '../shared/types'
import { EwelinkPanel, ewelinkSummary, ewelinkViewKey } from './EwelinkPanel'

// The relay command layer is always mocked: nothing here can reach eWeLink or a relay.
const property = { id: 1, name: 'Fixture', timeZone: 'Europe/Sofia' }
const now = () => new Date().toISOString()
const hoursAgo = (hours: number) => new Date(Date.now() - hours * 3600_000).toISOString()

function relay(patch: Partial<EwelinkDevice> = {}): EwelinkDevice {
  const time = now()
  return {
    id: 'inverter', name: 'Inverter In', model: 'PSF-X67', roomId: null, connectivity: 'online', seenAt: time, quality: 'fresh',
    hasRelay: true, relay: true, relayAt: time, relayQuality: 'fresh', relayCapable: true, canWriteRelay: true,
    relayControlStatus: 'enabled', requiresRelayConfirmation: true, deviceId: 679, icon: 'inverterIn',
    measurements: [
      { metric: 'activePower', unit: 'W', observedAt: time, number: 500, flag: null, code: null, quality: 'fresh' },
      { metric: 'voltage', unit: 'V', observedAt: time, number: 231, flag: null, code: null, quality: 'fresh' },
      { metric: 'current', unit: 'A', observedAt: time, number: 2.2, flag: null, code: null, quality: 'fresh' },
    ],
    ...patch,
  }
}

function state(devices: EwelinkDevice[], patch: Partial<EwelinkState> = {}): EwelinkState {
  return { status: 'connected', manage: true, lastSuccess: now(), nextSync: hoursAgo(-0.1), devices, unassigned: [],
    canConfigureConfirmation: true, ...patch }
}

function view() {
  return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
    <MemoryRouter><EwelinkPanel property={property} /></MemoryRouter></QueryClientProvider>)
}

let command: ReturnType<typeof vi.spyOn>
beforeEach(() => {
  command = vi.spyOn(api, 'commandEwelinkRelay').mockResolvedValue({ id: 'c1', status: 'confirmed', open: false })
  vi.spyOn(api, 'devicePreferences').mockResolvedValue({ order: {}, hidden: [] })
  vi.spyOn(api, 'prepareEwelinkElectricalViewer').mockResolvedValue(async () => {})
})
afterEach(() => {
  vi.restoreAllMocks()
  localStorage.clear()
})

describe('relay confirmation', () => {
  it('asks before a command to a device that requires confirmation; Отказ and Esc send nothing', async () => {
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay()]))
    view()
    const power = await screen.findByRole('button', { name: 'Изключи Inverter In' })
    expect(power).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByRole('img', { name: 'Иска потвърждение' })).toBeInTheDocument()

    fireEvent.click(power)
    let dialog = screen.getByRole('dialog', { name: 'Изключи Inverter In?' })
    expect(dialog).toHaveTextContent('Сега: включено · 500 W')
    expect(within(dialog).getByRole('button', { name: 'Отказ' })).toHaveFocus()
    fireEvent.click(within(dialog).getByRole('button', { name: 'Отказ' }))
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()

    fireEvent.click(power)
    dialog = screen.getByRole('dialog', { name: 'Изключи Inverter In?' })
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    expect(command).not.toHaveBeenCalled()

    fireEvent.click(power)
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Изключи' }))
    await waitFor(() => expect(command).toHaveBeenCalledExactlyOnceWith(1, 'inverter', false, true))
  })

  it('switches an exempt device (the boiler) at once, unconfirmed, with the same feedback', async () => {
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ id: 'boiler', name: 'Boiler', icon: 'boiler', relay: false,
      requiresRelayConfirmation: false })]))
    view()
    fireEvent.click(await screen.findByRole('button', { name: 'Включи Boiler' }))
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    await waitFor(() => expect(command).toHaveBeenCalledExactlyOnceWith(1, 'boiler', true, false))
    expect(await screen.findByText('Потвърдено')).toBeInTheDocument()
    expect(screen.queryByText('Confirmed')).not.toBeInTheDocument()
    expect(screen.queryByRole('img', { name: 'Иска потвърждение' })).not.toBeInTheDocument()
  })

  it('shows an error with Опитай пак that asks for confirmation again', async () => {
    command.mockRejectedValueOnce(new ApiError(409, 'relayUnavailable'))
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay()]))
    view()
    fireEvent.click(await screen.findByRole('button', { name: 'Изключи Inverter In' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Изключи' }))
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Релето не е достъпно с прясно състояние.')
    fireEvent.click(within(alert).getByRole('button', { name: 'Опитай пак' }))
    expect(screen.getByRole('dialog', { name: 'Изключи Inverter In?' })).toBeInTheDocument()
    expect(command).toHaveBeenCalledTimes(1)
  })
})

describe('confirmation setting', () => {
  it('asks before turning confirmation off and turns it on at once', async () => {
    const set = vi.spyOn(api, 'setDeviceConfirmation').mockResolvedValue({ id: 679 })
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay(), relay({ id: 'boiler', name: 'Boiler', deviceId: 681,
      requiresRelayConfirmation: false })]))
    view()
    fireEvent.click(await screen.findByRole('button', { name: 'Действия за Inverter In' }))
    const toggle = screen.getByRole('menuitemcheckbox', { name: /Искай потвърждение при вкл\./ })
    expect(toggle).toHaveAttribute('aria-checked', 'true')
    fireEvent.click(toggle)
    const dialog = screen.getByRole('dialog', { name: 'Без потвърждение?' })
    expect(dialog).toHaveTextContent('Командите към Inverter In ще се изпълняват без потвърждение. Продължи?')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Отказ' }))
    expect(set).not.toHaveBeenCalled()

    fireEvent.click(screen.getByRole('button', { name: 'Действия за Inverter In' }))
    fireEvent.click(screen.getByRole('menuitemcheckbox', { name: /Искай потвърждение/ }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Продължи' }))
    await waitFor(() => expect(set).toHaveBeenCalledExactlyOnceWith(1, 679, false))

    fireEvent.click(screen.getByRole('button', { name: 'Действия за Boiler' }))
    const off = screen.getByRole('menuitemcheckbox', { name: /Искай потвърждение/ })
    expect(off).toHaveAttribute('aria-checked', 'false')
    fireEvent.click(off)
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument()
    await waitFor(() => expect(set).toHaveBeenLastCalledWith(1, 681, true))
  })

  it('offers the setting only to an Owner and keeps relay writes in the same menu', async () => {
    const writes = vi.spyOn(api, 'setEwelinkRelayWrites').mockResolvedValue(undefined)
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ relayControlStatus: 'deviceDisabled', canWriteRelay: false })],
      { canConfigureConfirmation: false }))
    view()
    const power = await screen.findByRole('button', { name: 'Изключи Inverter In' })
    expect(power).toBeDisabled()
    expect(power).toHaveAttribute('title', 'Управлението е изключено')
    expect(power.querySelector('.lucide-lock')).toBeInTheDocument()
    expect(screen.queryByText(/Relay writes are off/)).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Действия за Inverter In' }))
    expect(screen.queryByRole('menuitemcheckbox')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('menuitem', { name: 'Разреши управление' }))
    await waitFor(() => expect(writes).toHaveBeenCalledExactlyOnceWith(1, 'inverter', true))
  })
})

describe('card states', () => {
  it('mutes four-hour-old values with a yellow age chip and a local-time tooltip', async () => {
    const old = hoursAgo(4.2)
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ measurements: [
      { metric: 'activePower', unit: 'W', observedAt: old, number: 349, flag: null, code: null, quality: 'stale' },
      { metric: 'voltage', unit: 'V', observedAt: old, number: 229, flag: null, code: null, quality: 'stale' },
    ] })]))
    view()
    const chip = await screen.findByText('преди 4 ч')
    expect(chip).toHaveAttribute('data-tone', 'warn')
    expect(chip.getAttribute('title')).toMatch(/^Последни данни /)
    expect(chip.getAttribute('title')).not.toMatch(/UTC|T\d\d:|Z$/)
    expect(chip.closest('.ewelink-values')).toHaveAttribute('data-stale', 'true')
    expect(screen.queryByText(/Cloud snapshot received/)).not.toBeInTheDocument()
  })

  it('shows a read-only sensor without a power button', async () => {
    const time = now()
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ id: 'thr', name: 'THR pipe heater', model: 'THR320D', icon: 'pipeHeater',
      relayCapable: false, canWriteRelay: false, relayControlStatus: 'unsupported', requiresRelayConfirmation: true, measurements: [
        { metric: 'temperature', unit: '°C', observedAt: time, number: 4.5, flag: null, code: null, quality: 'fresh' },
        { metric: 'humidity', unit: '%', observedAt: time, number: 81, flag: null, code: null, quality: 'fresh' },
      ] })]))
    view()
    const card = (await screen.findByRole('heading', { name: 'THR pipe heater' })).closest('.ewelink-card') as HTMLElement
    expect(within(card).getByText('Само наблюдение')).toBeInTheDocument()
    expect(within(card).queryByRole('button', { name: /Включи|Изключи/ })).not.toBeInTheDocument()
    expect(within(card).queryByRole('img', { name: 'Иска потвърждение' })).not.toBeInTheDocument()
    expect(within(card).getByText('4.5 °C', { selector: 'strong' })).toBeInTheDocument()
    expect(card.querySelector('.daikin-ambient')).toHaveTextContent('81%')
  })

  it('locks an offline relay and says since when its data is', async () => {
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ id: 'pump', name: 'Heatpump', icon: 'heatPump', connectivity: 'offline',
      quality: 'stale', relay: false })]))
    view()
    const power = await screen.findByRole('button', { name: 'Включи Heatpump' })
    expect(power).toBeDisabled()
    expect(power).toHaveAttribute('title', 'Устройството е офлайн')
    expect(screen.getByText(/^Офлайн от /)).toHaveAttribute('data-tone', 'alarm')
    expect(screen.getByRole('img', { name: /^Офлайн/ })).toHaveAttribute('data-tone', 'offline')
    expect(power.closest('.ewelink-card')).toHaveAttribute('data-offline', 'true')
  })

  it('moves model, snapshot and electrical reporting details into Детайли and opens them in Подробно', async () => {
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ electricalReporting: { status: 'deviceUnavailable', providerCode: 504 } })]))
    view()
    const details = (await screen.findByText('Детайли')).closest('details')!
    expect(details).not.toHaveAttribute('open')
    expect(within(details).getByText('PSF-X67')).toBeInTheDocument()
    expect(within(details).getByText(/не отговори за отчитане на мощност.*CoolKit code 504/)).toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Подробно' }))
    expect(details).toHaveAttribute('open')
    expect(localStorage.getItem(ewelinkViewKey)).toBe('detailed')
  })
})

describe('page', () => {
  it('summarizes the devices, shows the sync line and a partial-inventory chip', async () => {
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay(), relay({ id: 'b', name: 'Boiler', relay: false }),
      relay({ id: 'p', name: 'Heatpump', connectivity: 'offline', relay: false })], { status: 'partial' }))
    view()
    expect(await screen.findByText('2 онлайн · 1 офлайн · 1 включени')).toBeInTheDocument()
    expect(screen.getByText(/^Синхронизирано \d\d:\d\d/)).toHaveTextContent(/· следваща (\d\d\.\d\d\.\d{4}, )?\d\d:\d\d/)
    expect(screen.getByText('Частични данни')).toHaveAttribute('title', 'eWeLink returned a partial inventory.')
    expect(ewelinkSummary([])).toBe('0 онлайн · 0 офлайн · 0 включени')
  })

  it('keeps Force Refresh as a button and asks before disconnecting from the account menu', async () => {
    const update = vi.spyOn(api, 'updateEwelink').mockResolvedValue(undefined)
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay()]))
    view()
    expect(await screen.findByRole('button', { name: 'Force Refresh' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Disconnect account' })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'eWeLink account actions' }))
    fireEvent.click(screen.getByRole('menuitem', { name: 'Disconnect account…' }))
    const dialog = screen.getByRole('dialog', { name: 'Disconnect the eWeLink account?' })
    fireEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }))
    expect(update).not.toHaveBeenCalled()
    fireEvent.click(screen.getByRole('button', { name: 'eWeLink account actions' }))
    fireEvent.click(screen.getByRole('menuitem', { name: 'Disconnect account…' }))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Disconnect account' }))
    await waitFor(() => expect(update).toHaveBeenCalledExactlyOnceWith(1, 'disconnect'))
  })

  it('reports Force Refresh results in a toast instead of a lingering line', async () => {
    const update = vi.spyOn(api, 'updateEwelink').mockResolvedValueOnce(undefined)
      .mockRejectedValueOnce(new ApiError(429, 'rateLimited'))
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay()]))
    view()
    fireEvent.click(await screen.findByRole('button', { name: 'Force Refresh' }))
    expect((await screen.findByText('Refresh succeeded.')).closest('.toast')).toHaveAttribute('role', 'status')
    fireEvent.click(screen.getByRole('button', { name: 'Force Refresh' }))
    const alert = await screen.findByRole('alert')
    expect(alert).toHaveTextContent('Refresh rate-limited. eWeLink temporarily limited requests.')
    fireEvent.click(within(alert).getByRole('button', { name: 'Затвори' }))
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
    expect(update).toHaveBeenCalledTimes(2)
  })

  it('keeps long card names on one line with the full name as a tooltip', async () => {
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ name: 'Heatpump outdoor unit with a long name' })]))
    view()
    const name = await screen.findByRole('heading', { name: 'Heatpump outdoor unit with a long name' })
    expect(name).toHaveAttribute('title', 'Heatpump outdoor unit with a long name')
    expect(name).toHaveClass('daikin-name')
    expect(screen.getByRole('img', { name: 'Иска потвърждение' }).closest('.daikin-power-wrap')).not.toBeNull()
  })

  it('submits viewer presence only while visible', async () => {
    const send = vi.fn(async (_active: boolean) => {})
    vi.mocked(api.prepareEwelinkElectricalViewer).mockResolvedValue(send)
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ electricalReporting: { status: 'awaitingReport' } })],
      { canViewLiveElectrical: true }))
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible')
    const page = view()
    await waitFor(() => expect(send.mock.calls).toEqual([[true]]))
    visibility.mockReturnValue('hidden')
    fireEvent(document, new Event('visibilitychange'))
    await waitFor(() => expect(send.mock.calls).toEqual([[true], [false]]))
    page.unmount()
    expect(api.prepareEwelinkElectricalViewer).toHaveBeenCalledExactlyOnceWith(1, expect.any(String))
  })

  it('offers Assign here only on unassigned cards', async () => {
    const assign = vi.spyOn(api, 'assignEwelink').mockResolvedValue(undefined)
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay()], { unassigned: [relay({ id: 'new', name: 'New relay' })] }))
    view()
    const button = await screen.findByRole('button', { name: 'Assign here' })
    expect(screen.getAllByRole('button', { name: 'Assign here' })).toHaveLength(1)
    expect(screen.getByRole('heading', { name: 'New relay' }).closest('.ewelink-card')).toContainElement(button)
    expect(screen.queryByRole('combobox')).not.toBeInTheDocument()
    fireEvent.click(button)
    await waitFor(() => expect(assign).toHaveBeenCalledExactlyOnceWith(1, 'new', null))
  })
})

describe('today energy', () => {
  const day = (patch: Partial<DeviceEnergyDay>): DeviceEnergyDay => ({ deviceId: 679, date: '2026-11-30', source: 'estimated', kwh: 3.42,
    status: 'incomplete', coverage: 0.78, coveredSeconds: 0, elapsedSeconds: 0, dayStart: '2026-11-29T22:00:00Z', dayEnd: '2026-11-30T22:00:00Z',
    computedAt: '2026-11-30T21:45:00Z', ...patch })
  const row = (name: string) => screen.getByRole('heading', { name }).closest('.ewelink-card')!.querySelector('.ewelink-today') as HTMLElement

  it('shows a measured value, an estimate chip with coverage, and “—” with the reason when data is short', async () => {
    // “обновено 23:45” shows the time alone for a same-day update; pin today to the fixture's day so the test does not depend on the date.
    vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2026-11-30T21:50:00Z'))
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([
      relay({ id: 'a', name: 'Boiler', todayEnergy: day({ source: 'measured', status: 'measured', coverage: 1 }) }),
      relay({ id: 'b', name: 'Cooker', todayEnergy: day({}) }),
      relay({ id: 'c', name: 'Heatpump', todayEnergy: day({ kwh: 0.07, coverage: 0.06 }) }),
      relay({ id: 'd', name: 'Inverter out', todayEnergy: day({ source: 'none', kwh: null, status: 'noData', coverage: 0 }) }),
      relay({ id: 'e', name: 'Inverter In', todayEnergy: null }),
    ]))
    view()
    await screen.findByRole('heading', { name: 'Boiler' })
    expect(row('Boiler')).toHaveTextContent('Днес: 3.42 kWh')
    expect(row('Boiler')).toHaveAttribute('title', 'Измерено от устройството · обновено 23:45')
    expect(within(row('Boiler')).queryByText('оценка')).not.toBeInTheDocument()

    expect(row('Cooker')).toHaveTextContent('Днес: 3.42 kWh')
    expect(within(row('Cooker')).getByText('оценка')).toHaveAttribute('title',
      'Изчислено от моментната мощност · покритие 78% от деня · обновено 23:45')

    // Too little coverage: a short “оценка 6%” chip, the explanation only in the tooltip.
    expect(row('Heatpump')).toHaveTextContent(/^Днес: —оценка 6%$/)
    expect(within(row('Heatpump')).getByText('оценка 6%').getAttribute('title')).toMatch(/покриват само 6% от изминалата част от деня/)
    expect(row('Inverter out')).toHaveTextContent(/^Днес: —няма данни$/)
    expect(row('Inverter out')).toHaveAttribute('title', 'Няма записана мощност от полунощ · обновено 23:45')
    expect(row('Inverter In')).toHaveTextContent(/^Днес: —няма данни$/)
    expect(row('Inverter In').getAttribute('title')).toMatch(/още не е изчислена/)
    expect(document.body.textContent).not.toMatch(/UTC|21:45/)
  })

  it('omits the row on a device that reports no power', async () => {
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ id: 'thr', name: 'THR pipe heater', relayCapable: false, measurements: [
      { metric: 'temperature', unit: '°C', observedAt: now(), number: 4.5, flag: null, code: null, quality: 'fresh' }] })]))
    view()
    const card = (await screen.findByRole('heading', { name: 'THR pipe heater' })).closest('.ewelink-card')!
    expect(card.querySelector('.ewelink-today')).toBeNull()
  })
})

describe('energy history probe (100 days)', () => {
  const answer = {
    status: 'ok' as const, providerCode: 0, raw: '0a06030e0606', length: 12, requestedAt: now(),
    days: [{ index: 0, date: '2026-12-31', group: '0a0603', kwh: 10.63 }, { index: 1, date: '2026-12-30', group: '0e0606', kwh: 14.66 }],
    last7Kwh: 25.29, last30Kwh: 25.29, last100Kwh: 25.29, decodeError: null, deviceTimeZone: 2, closedKwh: 14.66, archived: false,
    dateRule: 'Index 0 is today (still open) in the property time zone; index i is today minus i days.',
  }

  it('is offered only to the operator on eligible meters and sends one confirmed request', async () => {
    const probe = vi.spyOn(api, 'probeEwelinkEnergyHistory').mockResolvedValue(answer)
    const writeText = vi.fn().mockResolvedValue(undefined)
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true })
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([
      relay({ canProbeEnergyHistory: true }),
      relay({ id: 'thermostat', name: 'Thermostat', model: 'THR320D', relayCapable: false, canProbeEnergyHistory: false }),
    ]))
    view()
    fireEvent.click(await screen.findByRole('button', { name: 'Действия за Inverter In' }))
    fireEvent.click(screen.getByRole('menuitem', { name: 'Провери историята (100 дни)…' }))
    let dialog = screen.getByRole('dialog', { name: 'Провери историята (100 дни): Inverter In' })
    expect(dialog).toHaveTextContent('Ще бъде изпратена една заявка за статистика към това реле. Затворените дни се записват само ако архивът на дневната енергия е включен.')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Отказ' }))
    expect(probe).not.toHaveBeenCalled()

    fireEvent.click(screen.getByRole('button', { name: 'Действия за Inverter In' }))
    fireEvent.click(screen.getByRole('menuitem', { name: 'Провери историята (100 дни)…' }))
    dialog = screen.getByRole('dialog')
    fireEvent.click(within(dialog).getByRole('button', { name: 'Изпрати заявката' }))
    const result = await screen.findByRole('dialog', { name: 'Дневни kWh за 100 дни · Inverter In' })
    expect(probe).toHaveBeenCalledExactlyOnceWith(1, 'inverter')
    expect(command).not.toHaveBeenCalled()
    expect(result).toHaveTextContent('7 дни25.29 kWh')
    expect(result).toHaveTextContent('100 дни25.29 kWh')
    expect(result).toHaveTextContent('Затворени дни14.66 kWh')
    expect(result).toHaveTextContent('Нищо не е записано: архивът на дневната енергия е изключен.')
    expect(result).not.toHaveTextContent('SonoffLAN')
    expect(result).toHaveTextContent('Часова зона на устройството: +2.')
    const rows = within(result).getAllByRole('row')
    expect(rows).toHaveLength(3)
    expect(rows[1]).toHaveTextContent('031.12.202610.63 kWh0a0603')
    expect(rows[2]).toHaveTextContent('130.12.202614.66 kWh0e0606')
    fireEvent.click(within(result).getByRole('button', { name: 'Копирай суровия низ' }))
    await waitFor(() => expect(writeText).toHaveBeenCalledWith('0a06030e0606'))
    expect(await within(result).findByRole('status')).toHaveTextContent('Копирано.')

    // The thermostat has no probe item.
    fireEvent.click(within(result).getByRole('button', { name: 'Затвори' }))
    fireEvent.click(screen.getByRole('button', { name: 'Действия за Thermostat' }))
    expect(screen.queryByRole('menuitem', { name: /Провери историята/ })).not.toBeInTheDocument()
  })

  it('explains deviceUnavailable and noData results and a rateLimited refusal', async () => {
    const probe = vi.spyOn(api, 'probeEwelinkEnergyHistory')
      .mockResolvedValueOnce({ ...answer, status: 'deviceUnavailable', providerCode: 504, raw: null, length: null, days: [],
        last7Kwh: null, last30Kwh: null, last100Kwh: null })
      .mockResolvedValueOnce({ ...answer, status: 'noData', raw: null, length: null, days: [], last7Kwh: null, last30Kwh: null, last100Kwh: null })
      .mockRejectedValueOnce(new ApiError(429, 'rateLimited'))
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ canProbeEnergyHistory: true })]))
    view()
    async function run() {
      fireEvent.click(await screen.findByRole('button', { name: 'Действия за Inverter In' }))
      fireEvent.click(screen.getByRole('menuitem', { name: 'Провери историята (100 дни)…' }))
      fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'Изпрати заявката' }))
    }
    await run()
    let result = await screen.findByRole('dialog', { name: /Дневни kWh/ })
    expect(within(result).getByRole('alert')).toHaveTextContent('Релето не отговори (CoolKit 504')
    expect(within(result).queryByRole('table')).not.toBeInTheDocument()
    fireEvent.keyDown(result, { key: 'Escape' })

    await run()
    result = await screen.findByRole('dialog', { name: /Дневни kWh/ })
    expect(within(result).getByRole('alert')).toHaveTextContent('не изпрати данни до 10 секунди')
    fireEvent.keyDown(result, { key: 'Escape' })

    await run()
    const confirm = screen.getByRole('dialog', { name: /Провери историята/ })
    expect(await within(confirm).findByRole('alert')).toHaveTextContent('вече е пускана през последните 10 минути')
    expect(probe).toHaveBeenCalledTimes(3)
  })

  it('is not offered to a viewer who is not the operator', async () => {
    vi.spyOn(api, 'ewelink').mockResolvedValue(state([relay({ canProbeEnergyHistory: true })], { manage: false, canConfigureConfirmation: false }))
    view()
    await screen.findByText('Inverter In')
    const menu = screen.queryByRole('button', { name: 'Действия за Inverter In' })
    if (menu) {
      fireEvent.click(menu)
      expect(screen.queryByRole('menuitem', { name: /Провери историята/ })).not.toBeInTheDocument()
    }
  })
})
