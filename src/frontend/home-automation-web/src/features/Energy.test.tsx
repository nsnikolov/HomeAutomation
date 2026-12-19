import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { api } from '../shared/api'
import type { Device, PropertyState } from '../shared/types'
import { Energy, energyOf } from './Energy'

const property = { id: 3, name: 'Fixture', timeZone: 'Europe/Sofia' }
const inverter: Device = {
  id: 1, roomId: null, name: 'Growatt master', manufacturer: 'Growatt', model: 'SPF 5000 ES', kind: 'inverter', connectivity: 'online',
  faultCode: null, lastContactAt: null, quality: 'fresh',
  endpoints: [{ id: 11, name: 'Main', capabilities: [{ code: 'batteryPower', access: 'readOnly' }], measurements: [] }],
}
const relay: Device = { ...inverter, id: 2, name: 'Water heater relay', manufacturer: 'Tongou', kind: 'smartSwitch',
  endpoints: [{ id: 12, name: 'Main', capabilities: [{ code: 'powerMeasurement', access: 'readOnly' }], measurements: [] }] }
const state = (devices: Device[]): PropertyState => ({ devices, installation: [], alerts: [] })

afterEach(() => { vi.restoreAllMocks() })

function view(current?: PropertyState) {
  return render(<QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
    <MemoryRouter><Energy property={property} state={current} pollSeconds={300} /></MemoryRouter>
  </QueryClientProvider>)
}

describe('energy without the simulator', () => {
  it('charts provider readings only and offers no simulator counter card', async () => {
    const history = vi.spyOn(api, 'history').mockResolvedValue([])
    view(state([inverter, relay]))
    expect(await screen.findByRole('heading', { name: 'Battery power' })).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: /Water heater energy counter/ })).not.toBeInTheDocument()
    expect(history).toHaveBeenCalledWith(3, 'batteryPower', 1, 11, expect.anything())
    expect(history).not.toHaveBeenCalledWith(3, 'energy', expect.anything(), expect.anything(), expect.anything())
    expect((await screen.findAllByText('No provider readings were recorded in this range.')).length).toBeGreaterThan(0)
    expect(screen.queryByText(/kWh|\d+ W/)).not.toBeInTheDocument()
  })

  it('says when no connected device reports battery power instead of inventing one', async () => {
    vi.spyOn(api, 'history').mockResolvedValue([])
    view(state([relay]))
    expect(await screen.findByText('No connected device reports battery power.')).toBeInTheDocument()
    expect(screen.queryByRole('heading', { name: 'Battery power' })).not.toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Solar and household power' })).toBeInTheDocument()
  })

  it('shows the latest recorded provider value with its gaps', async () => {
    vi.spyOn(api, 'history').mockImplementation(async (_, metric) => metric === 'pvPower'
      ? [{ observedAt: '2026-11-26T10:00:00Z', number: 2100, flag: null, code: null },
        { observedAt: '2026-11-26T10:05:00Z', number: 2200, flag: null, code: null }]
      : [])
    view(state([]))
    expect(await screen.findByText('2,200 W')).toBeInTheDocument()
    expect(screen.getAllByText('—').length).toBeGreaterThan(0)
  })
})

describe('energy from recorded power', () => {
  const at = (minute: number, watts: number | null) => ({ observedAt: new Date(Date.UTC(2026, 11, 18, 10, minute)).toISOString(), number: watts, flag: null, code: null })
  const from = Date.UTC(2026, 11, 18, 10, 0), to = Date.UTC(2026, 11, 18, 11, 0)

  it('integrates steady power over the covered time', () => {
    const points = Array.from({ length: 13 }, (_, index) => at(index * 5, 1200))
    const energy = energyOf(points, 300, from, to)
    expect(energy.wh).toBeCloseTo(1200)
    expect(energy.coverage).toBe(1)
  })

  it('adds nothing across a gap and reports the lower coverage', () => {
    const energy = energyOf([at(0, 1000), at(5, 1000), at(40, 1000), at(45, 1000)], 300, from, to)
    expect(energy.wh).toBeCloseTo(1000 * 10 / 60)
    expect(energy.coverage).toBeCloseTo(10 / 60)
  })

  it('keeps charge and discharge apart, also inside a segment that crosses zero', () => {
    const energy = energyOf([at(0, 600), at(5, 600), at(10, -600), at(15, -600)], 300, from, to)
    // 0–5 min: 50 Wh; 5–10 min crosses zero at 7.5 min: 12.5 Wh charged, then 12.5 Wh discharged; 10–15 min: 50 Wh discharged.
    expect(energy.positiveWh).toBeCloseTo(50 + 12.5)
    expect(energy.negativeWh).toBeCloseTo(-12.5 - 50)
    expect(energy.wh).toBeCloseTo(0)
  })

  it('ignores readings outside the window and invalid values', () => {
    expect(energyOf([at(-10, 5000), at(0, null), at(5, 100)], 300, from, to)).toMatchObject({ wh: 0, coveredSeconds: 0 })
  })
})
