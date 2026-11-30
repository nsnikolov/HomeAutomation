import { render, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { describe, expect, it } from 'vitest'
import type { DashboardGroup, DashboardReading, DashboardSource, Metric } from '../shared/types'
import { DashboardGroups } from './DashboardWidgets'
import { getTileIcon } from './dashboardTileIcons'
import { formatDateTime } from '../shared/dates'
import { BatteryLevelGlyph, TileIcon } from './TileIcon'

describe('getTileIcon', () => {
  it.each<[string, Metric, string | null, string, string]>([
    ['room temperature', 'temperature', '°C', 'thermometer', 'temperature'],
    ['outdoor temperature', 'outdoorTemperature', '°C', 'thermometerOutdoor', 'outdoor'],
    ['heat pump leaving water', 'leavingWaterTemperature', '°C', 'thermometerWater', 'water'],
    ['heat pump water target', 'targetLeavingWaterTemperature', '°C', 'thermometerWater', 'water'],
    ['air conditioner target', 'targetTemperature', '°C', 'targetTemperature', 'target'],
    ['heating emergency', 'heatingEmergency', null, 'heater', 'heating'],
    ['heating warning', 'heatingWarning', null, 'heater', 'heating'],
    ['PV power', 'pvPower', 'W', 'solar', 'solar'],
    ['PV energy today', 'pvEnergyToday', 'kWh', 'solar', 'solar'],
    ['active power', 'activePower', 'W', 'power', 'power'],
    ['household load', 'householdPower', 'W', 'power', 'power'],
    ['grid import', 'gridImportPower', 'W', 'grid', 'grid'],
    ['inverter AC input (import)', 'acInputPower', 'W', 'grid', 'grid'],
    ['eWeLink inverter in/out relay', 'switchOn', null, 'inverterInOut', 'power'],
    ['battery charge', 'batterySoc', '%', 'battery', 'battery'],
    ['battery voltage', 'voltage', 'V', 'voltage', 'voltage'],
    ['grid voltage', 'gridVoltage', 'V', 'voltage', 'voltage'],
    ['humidity', 'humidity', '%', 'humidity', 'humidity'],
    ['current', 'current', 'A', 'current', 'power'],
  ])('maps %s by type', (_, metric, unit, icon, tone) => {
    expect(getTileIcon({ metric, unit })).toMatchObject({ icon, tone })
  })

  it('ignores the user label and uses a neutral icon for an unknown type', () => {
    expect(getTileIcon({ metric: 'somethingNew', unit: null })).toEqual({ icon: 'neutral', tone: 'neutral' })
    expect(getTileIcon({ metric: undefined, unit: undefined })).toEqual({ icon: 'neutral', tone: 'neutral' })
    expect(getTileIcon({ metric: 'toString', unit: 'lux' })).toEqual({ icon: 'neutral', tone: 'neutral' })
  })

  it('falls back to the unit for metrics this build does not know', () => {
    expect(getTileIcon({ metric: 'futureMetric', unit: ' V ' })).toMatchObject({ icon: 'voltage', tone: 'voltage' })
    expect(getTileIcon({ metric: 'futureMetric', unit: 'A' })).toMatchObject({ icon: 'current', tone: 'power' })
    expect(getTileIcon({ metric: 'futureMetric', unit: '°C' })).toMatchObject({ icon: 'thermometer', tone: 'temperature' })
    expect(getTileIcon({ metric: 'futureMetric', unit: 'kW' })).toMatchObject({ icon: 'power', tone: 'power' })
  })

  it('fills the battery by its percentage and clamps out-of-range readings', () => {
    expect(getTileIcon({ metric: 'batterySoc', unit: '%', number: 0 }).level).toBe(0)
    expect(getTileIcon({ metric: 'batterySoc', unit: '%', number: 35 }).level).toBeCloseTo(0.35)
    expect(getTileIcon({ metric: 'batterySoc', unit: '%', number: 100 }).level).toBe(1)
    expect(getTileIcon({ metric: 'batterySoc', unit: '%', number: 140 }).level).toBe(1)
    expect(getTileIcon({ metric: 'batterySoc', unit: '%', number: -5 }).level).toBe(0)
    expect(getTileIcon({ metric: 'batterySoc', unit: '%', number: null }).level).toBeNull()
    expect(getTileIcon({ metric: 'batterySoc', unit: '%', number: Number.NaN }).level).toBeNull()
  })

  it('marks heating active only for a shown ON reading', () => {
    expect(getTileIcon({ metric: 'heatingEmergency', flag: true })).toEqual({ icon: 'heater', tone: 'heating', active: true })
    expect(getTileIcon({ metric: 'heatingEmergency', flag: false })).toEqual({ icon: 'heater', tone: 'heating', active: false })
    expect(getTileIcon({ metric: 'heatingEmergency', flag: null }).active).toBe(false)
    expect(getTileIcon({ metric: 'temperature', number: 21 }).active).toBeUndefined()
  })
})

describe('TileIcon', () => {
  const fill = (level: number | null) =>
    render(<svg><BatteryLevelGlyph level={level} /></svg>).container.querySelector('[data-battery-fill]')

  it('draws the battery bar in proportion to the charge', () => {
    expect(fill(0)).toBeNull()
    expect(fill(null)).toBeNull()
    expect(fill(0.35)).toHaveAttribute('width', '3.9')
    expect(fill(1)).toHaveAttribute('width', '11')
  })

  it('is hidden from assistive technology and mutes heating when OFF', () => {
    const { container, rerender } = render(<TileIcon model={getTileIcon({ metric: 'heatingEmergency', flag: false })} />)
    const badge = container.querySelector('.monitor-tile-icon')!
    expect(badge).toHaveAttribute('aria-hidden', 'true')
    expect(badge).toHaveAttribute('data-tone', 'heating')
    expect(badge).toHaveAttribute('data-muted', 'true')
    rerender(<TileIcon model={getTileIcon({ metric: 'heatingEmergency', flag: true })} />)
    expect(container.querySelector('.monitor-tile-icon')).not.toHaveAttribute('data-muted')
  })
})

describe('dashboard tiles', () => {
  const now = Date.parse('2026-11-29T08:00:00Z')
  const reading = (patch: Partial<DashboardReading>, age = 60000): DashboardReading => ({
    number: null, flag: null, code: null, observedAt: new Date(now - age).toISOString(), provenance: 'provider', ...patch,
  })
  const source = (key: string, metric: Metric, unit: string | null, value: DashboardReading | null): DashboardSource => ({
    key, provider: 'growatt', deviceId: key, deviceName: key, channel: null, metric, unit, route: '/properties/3/growatt', reading: value,
  })
  const sources = new Map([
    source('soc', 'batterySoc', '%', reading({ number: 35 })),
    source('heat', 'heatingEmergency', null, reading({ flag: true })),
    source('staleSoc', 'batterySoc', '%', reading({ number: 80 }, -3600000)),
    source('pv', 'pvPower', 'W', reading({ number: 1200 })),
  ].map(item => [item.key, item]))
  const groups = (mode: 'compact' | 'detailed'): DashboardGroup[] => [{
    id: 'house', title: 'Къща', hidden: false, collapsed: false, widgets: [{
      id: 'w', title: 'Инвертор', mode, navigationSource: null,
      values: ['soc', 'heat', 'staleSoc', 'pv'].map(key => ({ id: key, sourceKey: key, label: `Етикет ${key}` })),
    }],
  }]

  it('shows the reading time in the property time zone without the UTC instant', () => {
    const observedAt = '2026-11-29T20:55:00Z'
    const at = Date.parse(observedAt)
    const local = formatDateTime(observedAt, 'Europe/Sofia')
    expect(local).not.toBe(formatDateTime(observedAt, 'UTC'))
    expect(local).toMatch(/22:55|10:55/)
    const one = new Map([['t', { ...source('t', 'temperature', '°C', reading({ number: 21 })), reading: {
      number: 21, flag: null, code: null, observedAt, provenance: 'provider' as const } }]])
    const tile = (mode: 'compact' | 'detailed') => render(<MemoryRouter><DashboardGroups sources={one} now={at + 60000}
      property={{ id: 3, name: 'P', timeZone: 'Europe/Sofia' }} views={new Map([['w', { mode, expanded: true }]])}
      onViewChange={() => {}} groups={[{ id: 'g', title: 'Къща', hidden: false, collapsed: false, widgets: [{ id: 'w', title: 'Стая', mode, navigationSource: null,
        values: [{ id: 't', sourceKey: 't', label: 'Температура' }] }] }]} /></MemoryRouter>)
    const { container, unmount } = tile('compact')
    const title = container.querySelector('.monitor-measure strong')!.getAttribute('title')!
    expect(title).toContain(local)
    expect(title).not.toMatch(/UTC|GMT|20:55|T20|Z\b|\(/)
    unmount()
    const detailed = tile('detailed').container.querySelector('.monitor-measure-detail time')!
    expect(detailed).toHaveTextContent(local)
    expect(detailed).toHaveAttribute('dateTime', observedAt)
  })

  it.each(['compact', 'detailed'] as const)('shows a decorative badge before each label in %s view', mode => {
    const { container } = render(<MemoryRouter><DashboardGroups groups={groups(mode)} sources={sources}
      property={{ id: 3, name: 'P', timeZone: 'Europe/Sofia' }} now={now} views={new Map()} onViewChange={() => {}} /></MemoryRouter>)
    const tiles = Array.from(container.querySelectorAll('.monitor-measure'))
    expect(tiles).toHaveLength(4)
    for (const tile of tiles) expect(tile.firstElementChild).toHaveClass('monitor-tile-icon')
    expect(tiles.map(tile => tile.querySelector('.monitor-tile-icon')!.getAttribute('data-icon')))
      .toEqual(['battery', 'heater', 'battery', 'solar'])
    expect(tiles[0].querySelector('[data-battery-fill]')).toHaveAttribute('width', '3.9')
    expect(tiles[1].querySelector('.monitor-tile-icon')).not.toHaveAttribute('data-muted')
    // An invalid reading shows "—", so the icon must not suggest a charge level.
    expect(tiles[2].querySelector('[data-battery-fill]')).toBeNull()
    expect(within(tiles[3] as HTMLElement).getByText('Етикет pv')).toBeInTheDocument()
    expect(container.querySelector('[aria-hidden="true"] .monitor-measure-label')).toBeNull()
  })
})
