import { webcrypto } from 'node:crypto'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter, Route, Routes } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../shared/api'
import { formatDateTime } from '../shared/dates'
import type { DashboardGroup, DashboardReading, DashboardSnapshot, DashboardSource } from '../shared/types'
import { Dashboard, dashboardViewKey } from './Dashboard'
import { DashboardGroups, dashboardFreshness, useDashboardTime } from './DashboardWidgets'

const email = 'viewer@example.test'
const property = { id: 3, name: 'Test property', timeZone: 'Europe/Sofia' }
const now = Date.parse('2026-11-24T08:00:00Z')
const reading = (number: number, age: number): DashboardReading => ({
  number, flag: null, code: null, observedAt: new Date(now - age).toISOString(), provenance: 'serverReceived',
})
const source: DashboardSource = {
  key: 'ewelink:fixture:ActivePower', provider: 'ewelink', deviceId: 'fixture', deviceName: 'Heater', metric: 'activePower',
  unit: 'W', channel: null, route: '/properties/3/ewelink', reading: reading(0, 5 * 60000),
}
/** A layout saved before tiles had variants and sizes: no variant, size or parts on any value. */
const groups: DashboardGroup[] = [{
  id: 'electrical', title: 'Electrical', hidden: false, collapsed: true,
  widgets: Array.from({ length: 3 }, (_, index) => ({
    id: `widget-${index}`, title: `Widget ${index + 1}`, mode: 'compact', navigationSource: source.key, width: 2, measurementColumns: 3,
    values: Array.from({ length: 3 }, (_, value) => ({
      id: `reading-${index}-${value}`, sourceKey: value === 1 ? 'removed' : source.key, label: `Value ${index + 1}.${value + 1}`,
    })),
  })),
}]

beforeEach(() => {
  vi.stubGlobal('crypto', webcrypto)
  localStorage.clear()
})

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

function page(snapshot: DashboardSnapshot | (() => Promise<DashboardSnapshot>)) {
  const load = vi.spyOn(api, 'dashboard')
  if (typeof snapshot === 'function') load.mockImplementation(snapshot)
  else load.mockResolvedValue(snapshot)
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const view = render(<QueryClientProvider client={client}><MemoryRouter><Dashboard property={property} live={false} email={email} />
  </MemoryRouter></QueryClientProvider>)
  return { load, client, view }
}

const tiles = (container: ParentNode = document) => Array.from(container.querySelectorAll<HTMLElement>('.dash-tile'))

describe('configurable dashboard', () => {
  it('uses the exact freshness boundaries and treats zero and textual readings as valid', () => {
    expect(dashboardFreshness(reading(0, 5 * 60000 - 1), now).tier).toBe('fresh')
    expect(dashboardFreshness(reading(0, 5 * 60000), now).tier).toBe('aging')
    expect(dashboardFreshness({ ...reading(0, 60 * 60000 - 1), number: null, flag: false }, now).tier).toBe('aging')
    expect(dashboardFreshness({ ...reading(0, 60 * 60000), number: null, code: 'heating' }, now).tier).toBe('old')
    expect(dashboardFreshness(null, now).tier).toBe('missing')
    expect(dashboardFreshness(reading(Infinity, 1), now).tier).toBe('missing')
    expect(dashboardFreshness(reading(2, -1), now).tier).toBe('missing')
    for (const observedAt of ['2026-11-24T07:00:00', '2026-02-30T07:00:00Z', 'invalid']) {
      expect(dashboardFreshness({ ...reading(0, 0), observedAt }, now).tier).toBe('missing')
    }
    expect(dashboardFreshness({ ...reading(0, 0), observedAt: '2026-11-24T09:00:00+02:00' }, now).tier).toBe('old')
  })

  it('advances freshness without telemetry or a refetch', () => {
    vi.useFakeTimers()
    vi.setSystemTime(now)
    const timed = { ...source, reading: reading(0, 5 * 60000 - 1) }
    const sources = [timed]
    function Clock() { return <output>{dashboardFreshness(timed.reading, useDashboardTime(sources)).tier}</output> }
    render(<Clock />)
    expect(screen.getByText('fresh')).toBeInTheDocument()
    act(() => vi.advanceTimersByTime(1))
    expect(screen.getByText('aging')).toBeInTheDocument()
    act(() => vi.advanceTimersByTime(55 * 60000))
    expect(screen.getByText('old')).toBeInTheDocument()
  })

  it('loads a layout saved before tile settings as the same small value tiles, and new data moves nothing', async () => {
    const { client } = page({ canEdit: false, revision: 'fixture', sources: [source], groups })
    await screen.findByRole('heading', { name: 'Widget 3' })
    const grid = document.querySelector('.dash-grid')!
    expect(screen.getByRole('heading', { level: 2, name: 'Electrical' }).parentElement?.parentElement).toBe(grid)
    expect(within(grid as HTMLElement).getAllByRole('heading', { level: 3 }).map(item => item.textContent))
      .toEqual(['Widget 1', 'Widget 2', 'Widget 3'])
    const before = tiles()
    expect(before.map(tile => tile.querySelector('.dash-tile-label')!.textContent))
      .toEqual(groups[0].widgets.flatMap(widget => widget.values.map(value => value.label)))
    expect(before.every(tile => tile.dataset.variant === 'value' && tile.dataset.size === 'small')).toBe(true)
    expect(before[1]).toHaveTextContent('—')
    expect(before[1].querySelector('.dash-tile-value')).toHaveAttribute('title', expect.stringContaining('no longer available'))
    expect(before[1]).toHaveAttribute('data-missing', 'true')

    act(() => { client.setQueryData(['property', property.id, 'dashboard'], {
      canEdit: false, revision: 'fixture', groups, sources: [{ ...source, reading: { ...reading(4200, 0), observedAt: new Date().toISOString() } }],
    }) })
    await waitFor(() => expect(screen.getAllByText('4,200 W').length).toBe(6))
    const after = tiles()
    expect(after).toEqual(before)
    expect(after.map(tile => `${tile.dataset.size}:${tile.querySelector('.dash-tile-label')!.textContent}`))
      .toEqual(before.map(tile => `${tile.dataset.size}:${tile.querySelector('.dash-tile-label')!.textContent}`))
  })

  it('routes tiles to their provider page and leaves missing or unsafe sources inert', () => {
    const tuya = { ...source, key: 'tuya:sensor:temp', provider: 'tuya', deviceName: 'Thermometer', route: '/properties/3/tuya' } satisfies DashboardSource
    const unsafe = { ...tuya, key: 'unsafe', route: '/properties/4/tuya' }
    const target = { ...groups[0], widgets: [{ ...groups[0].widgets[0], values: [
      { id: 'relay', label: 'Relay', sourceKey: source.key },
      { id: 'temp', label: 'Thermometer reading', sourceKey: tuya.key },
      { id: 'missing', label: 'Deleted source', sourceKey: 'removed' },
      { id: 'unsafe', label: 'Other property', sourceKey: unsafe.key },
    ] }] }
    render(<MemoryRouter initialEntries={['/']}>
      <Routes>
        <Route path="/" element={<DashboardGroups groups={[target]} sources={new Map([source, tuya, unsafe].map(item => [item.key, item]))}
          property={property} now={now} />} />
        <Route path={source.route} element={<h1>Provider detail</h1>} />
      </Routes>
    </MemoryRouter>)
    expect(screen.queryByRole('button')).not.toBeInTheDocument()
    expect(screen.getByRole('link', { name: /Open Thermometer for Thermometer reading/ })).toHaveAttribute('href', tuya.route)
    expect(screen.queryByRole('link', { name: /Deleted source|Other property/ })).not.toBeInTheDocument()
    expect(screen.getByText('—')).toBeInTheDocument()
    const navigation = screen.getByRole('link', { name: /Open Heater for Relay/ })
    expect(navigation).toHaveAttribute('href', source.route)
    fireEvent.click(navigation)
    expect(screen.getByRole('heading', { name: 'Provider detail' })).toBeInTheDocument()
  })

  it('keeps an empty dashboard read-only when the API denies editing', async () => {
    const catalog = vi.spyOn(api, 'dashboardSources')
    page({ groups: [], revision: 'initial', canEdit: false, sources: [] })
    expect(await screen.findByRole('heading', { name: 'No monitoring widgets yet' })).toBeInTheDocument()
    expect(screen.getByText('A property operator can configure this dashboard.')).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Configure dashboard' })).not.toBeInTheDocument()
    expect(catalog).not.toHaveBeenCalled()
  })

  it('shows the backend storage diagnosis for a dashboard 503', async () => {
    page(() => Promise.reject(new ApiError(503, undefined, 'The dashboard could not read its database. Check the backend log for the MySQL error.')))
    expect(await screen.findByRole('alert')).toHaveTextContent('Check the backend log for the MySQL error.')
  })

  it('switches the whole page between Compact and Detailed with the shared toggle and remembers the choice', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(now)
    const tuya = { ...source, key: 'tuya:thermometer:temp', provider: 'tuya', deviceName: 'Kitchen thermometer', metric: 'temperature',
      unit: '°C', reading: { ...reading(0, 0), observedAt: '2026-11-24T09:00:00+02:00', provenance: 'provider' } } satisfies DashboardSource
    const snapshot: DashboardSnapshot = { canEdit: false, revision: 'fixture', sources: [source, tuya], groups: [{ ...groups[0], widgets: [
      { ...groups[0].widgets[0], navigationSource: null, values: [{ id: 'p', sourceKey: source.key, label: null },
        { id: 't', sourceKey: tuya.key, label: null }] }] }] }
    const first = page(snapshot)
    const toggle = within(await screen.findByRole('group', { name: 'Dashboard display mode' }))
    expect(toggle.getByRole('button', { name: 'Compact' })).toHaveAttribute('aria-pressed', 'true')
    expect(document.querySelector('.dash-grid')).toHaveAttribute('data-mode', 'compact')
    expect(document.querySelector('.dash-tile-detail')).toBeNull()
    fireEvent.click(toggle.getByRole('button', { name: 'Detailed' }))
    expect(localStorage.getItem(dashboardViewKey)).toBe('detailed')
    const [power, thermometer] = tiles()
    expect(power.querySelector('.dash-tile-detail')).toHaveTextContent('eWeLink · Heater · 09:55')
    const local = formatDateTime('2026-11-24T09:00:00+02:00', property.timeZone)
    const time = thermometer.querySelector('.dash-tile-detail time')!
    expect(time).toHaveAttribute('title', local)
    expect(time).toHaveAttribute('dateTime', '2026-11-24T09:00:00+02:00')
    expect(thermometer.querySelector('.dash-tile-value')!.getAttribute('title')).toContain(local)
    expect(thermometer.querySelector('.dash-tile-value')!.getAttribute('title')).not.toMatch(/2026-11-24T|UTC|\+02:00|GMT/)
    first.view.unmount()
    page(snapshot)
    expect(within(await screen.findByRole('group', { name: 'Dashboard display mode' })).getByRole('button', { name: 'Detailed' }))
      .toHaveAttribute('aria-pressed', 'true')
    expect(first.load).toHaveBeenCalled()
  })

  it('reorders draft tiles by pointer and keyboard controls without saving on Cancel', async () => {
    const snapshot: DashboardSnapshot = { canEdit: true, revision: 'draft', sources: [source], groups: [
      { ...groups[0], widgets: [{ ...groups[0].widgets[0], values: [
        { id: 'first', sourceKey: source.key, label: 'First', colorMode: 'fixed', customColor: '#985006' },
        { id: 'middle', sourceKey: source.key, label: 'Middle' },
        { id: 'last', sourceKey: source.key, label: 'Last' },
      ] }] },
    ] }
    vi.spyOn(api, 'dashboardSources').mockResolvedValue([source])
    const save = vi.spyOn(api, 'saveDashboard').mockResolvedValue(undefined)
    const { view: { container } } = page(snapshot)
    const order = () => Array.from(container.querySelectorAll('[data-dashboard-value]'))
      .map(item => item.getAttribute('data-dashboard-value'))
    const open = async () => {
      fireEvent.click(await screen.findByRole('button', { name: 'Configure dashboard' }))
      await waitFor(() => expect(screen.getByRole('button', { name: 'Drag measurement 1' })).toBeEnabled())
    }
    await open()
    const grip = screen.getByRole('button', { name: 'Drag measurement 1' })
    Object.defineProperty(grip, 'setPointerCapture', { value: vi.fn() })
    const original = Object.getOwnPropertyDescriptor(document, 'elementFromPoint')
    Object.defineProperty(document, 'elementFromPoint', { configurable: true, value: () => container.querySelector('[data-dashboard-value="last"]') })
    try {
      const pointer = { pointerId: 1, button: 0, pointerType: 'mouse', isPrimary: true }
      fireEvent.pointerDown(grip, pointer)
      fireEvent.pointerUp(grip, pointer)
      expect(order()).toEqual(['middle', 'last', 'first'])
      fireEvent.click(screen.getByRole('button', { name: 'Move measurement 3 up' }))
      expect(order()).toEqual(['middle', 'first', 'last'])
      expect(save).not.toHaveBeenCalled()
    } finally {
      if (original) Object.defineProperty(document, 'elementFromPoint', original)
      else Reflect.deleteProperty(document, 'elementFromPoint')
    }
    fireEvent.click(screen.getByRole('button', { name: 'Cancel' }))
    await open()
    expect(order()).toEqual(['first', 'middle', 'last'])
    fireEvent.click(screen.getByRole('button', { name: 'Move measurement 1 down' }))
    fireEvent.click(screen.getByRole('button', { name: 'Save dashboard' }))
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save.mock.calls[0][2][0].widgets[0].values).toEqual([
      snapshot.groups[0].widgets[0].values[1],
      snapshot.groups[0].widgets[0].values[0],
      snapshot.groups[0].widgets[0].values[2],
    ])
  })

  it('creates, previews and saves a property layout from assigned sources', async () => {
    vi.spyOn(Date, 'now').mockReturnValue(now)
    let snapshot: DashboardSnapshot = { groups: [], revision: 'initial', canEdit: true, sources: [] }
    vi.spyOn(api, 'dashboardSources').mockResolvedValue([source])
    const save = vi.spyOn(api, 'saveDashboard').mockImplementation(async (_, __, saved) => {
      snapshot = { ...snapshot, groups: saved, sources: [source] }
    }).mockRejectedValueOnce(new ApiError(503, undefined, 'Ask a database administrator to check storage permissions.'))
    page(async () => snapshot)
    fireEvent.click(await screen.findByRole('button', { name: 'Configure dashboard' }))
    await waitFor(() => expect(screen.getByRole('button', { name: 'Add group' })).toBeEnabled())
    fireEvent.click(screen.getByRole('button', { name: 'Add group' }))
    fireEvent.change(screen.getByLabelText('Group title'), { target: { value: 'Utilities' } })
    fireEvent.click(screen.getByRole('button', { name: 'Add widget' }))
    fireEvent.change(screen.getByLabelText('Widget title'), { target: { value: 'Heater monitor' } })
    fireEvent.change(screen.getByLabelText('Provider'), { target: { value: source.provider } })
    fireEvent.change(screen.getByLabelText('Device'), { target: { value: source.deviceId } })
    fireEvent.change(screen.getByLabelText('Measurement', { exact: true }), { target: { value: source.key } })
    fireEvent.change(screen.getByLabelText('Value color'), { target: { value: '#985006' } })
    fireEvent.click(screen.getByText('Preview widget'))
    expect(screen.getByText('0 W')).toBeInTheDocument()
    expect(screen.queryByRole('link', { name: /Open Heater/ })).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'Save dashboard' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Ask a database administrator to check storage permissions. Your edits are still open.')
    expect(screen.getByLabelText('Group title')).toHaveValue('Utilities')
    expect(screen.getByLabelText('Measurement', { exact: true })).toHaveValue(source.key)
    fireEvent.click(screen.getByRole('button', { name: 'Save dashboard' }))
    const tile = await screen.findByRole('link', { name: /Open Heater/ })
    expect(tile).toHaveAttribute('href', source.route)
    expect(tile.querySelector('.dash-tile-value')).toHaveStyle({ color: '#985006' })
    expect(save).toHaveBeenCalledWith(3, 'initial', [expect.objectContaining({
      title: 'Utilities', widgets: [expect.objectContaining({ values: [expect.objectContaining({
        colorMode: 'fixed', customColor: '#985006', variant: 'value', size: 'small', parts: null })] })],
    })])
    expect(save).toHaveBeenCalledTimes(2)
  })

  it('changes a tile to a wide sum with short labels, relabels it and saves', async () => {
    const slave = { ...source, key: 'ewelink:slave:ActivePower', deviceId: 'slave', deviceName: 'Slave meter', reading: reading(389, 1000) }
    const master = { ...source, key: 'ewelink:master:ActivePower', deviceId: 'master', deviceName: 'Master meter', reading: reading(287, 1000) }
    let snapshot: DashboardSnapshot = { canEdit: true, revision: 'r1', sources: [master, slave], groups: [{ ...groups[0], widgets: [
      { ...groups[0].widgets[0], navigationSource: null, values: [{ id: 'load', sourceKey: master.key, label: null }] }] }] }
    vi.spyOn(api, 'dashboardSources').mockResolvedValue([master, slave])
    const save = vi.spyOn(api, 'saveDashboard').mockImplementation(async (_, __, saved) => { snapshot = { ...snapshot, groups: saved } })
    vi.spyOn(Date, 'now').mockReturnValue(now)
    page(async () => snapshot)
    fireEvent.click(await screen.findByRole('button', { name: 'Configure dashboard' }))
    await waitFor(() => expect(screen.getByLabelText('Tile type')).toBeEnabled())
    fireEvent.change(screen.getByLabelText('Tile type'), { target: { value: 'sum' } })
    fireEvent.change(screen.getByLabelText('Tile size'), { target: { value: 'wide' } })
    fireEvent.change(screen.getByLabelText('Custom label'), { target: { value: 'Load' } })
    expect(screen.getByLabelText('Sensor 1 measurement')).toHaveValue(master.key)
    fireEvent.change(screen.getByLabelText('Sensor 1 short label'), { target: { value: 'M' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save dashboard' }))
    expect(await screen.findByRole('alert')).toHaveTextContent('Choose 2 to 8 sensors for every sum tile')
    fireEvent.change(screen.getByLabelText('Sensor 2 provider'), { target: { value: 'ewelink' } })
    fireEvent.change(screen.getByLabelText('Sensor 2 device'), { target: { value: 'slave' } })
    fireEvent.change(screen.getByLabelText('Sensor 2 measurement'), { target: { value: slave.key } })
    fireEvent.change(screen.getByLabelText('Sensor 2 short label'), { target: { value: 'S' } })
    fireEvent.click(screen.getByRole('button', { name: 'Save dashboard' }))
    await waitFor(() => expect(save).toHaveBeenCalledTimes(1))
    expect(save.mock.calls[0][2][0].widgets[0].values[0]).toEqual(expect.objectContaining({
      id: 'load', sourceKey: master.key, label: 'Load', variant: 'sum', size: 'wide',
      parts: [{ sourceKey: master.key, label: 'M' }, { sourceKey: slave.key, label: 'S' }],
    }))
    const tile = await screen.findByRole('link', { name: /for Load: 676 W/ })
    expect(tile).toHaveAttribute('data-size', 'wide')
    expect(tile).toHaveAttribute('data-variant', 'sum')
    expect(tile.querySelector('.dash-tile-parts')).toHaveTextContent('M 287 · S 389')
  })
})
