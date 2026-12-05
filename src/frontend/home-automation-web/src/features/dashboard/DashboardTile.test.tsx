import { readFileSync } from 'node:fs'
import { render, screen } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { describe, expect, it } from 'vitest'
import { formatDateTime } from '../../shared/dates'
import type { DashboardReading, DashboardSource, DashboardValue, Metric } from '../../shared/types'
import { DashboardTile } from './DashboardTile'

const now = Date.parse('2026-11-30T10:00:00Z')
const sofia = 'Europe/Sofia'
const reading = (patch: Partial<DashboardReading>, ageMinutes = 1): DashboardReading => ({
  number: null, flag: null, code: null, observedAt: new Date(now - ageMinutes * 60000).toISOString(), provenance: 'provider', ...patch,
})
const source = (key: string, metric: Metric, unit: string | null, value: DashboardReading | null, deviceName = key): DashboardSource => ({
  key, provider: 'growatt', deviceId: key, deviceName, channel: null, metric, unit, route: '/properties/3/growatt', reading: value,
})
const sources = new Map([
  source('master', 'activePower', 'W', reading({ number: 287 }), 'Growatt master'),
  source('slave', 'activePower', 'W', reading({ number: 384 }), 'Growatt slave'),
  source('room', 'temperature', '°C', reading({ number: 20 }), 'Bedroom AC'),
  source('target', 'targetTemperature', '°C', reading({ number: 16 }), 'Bedroom AC'),
  source('heater', 'heatingEmergency', null, reading({ flag: true }), 'Altherma'),
  source('heaterOff', 'heatingEmergency', null, reading({ flag: false }), 'Altherma'),
  source('old', 'temperature', '°C', reading({ number: 8.5 }, 120), 'Greenhouse'),
  source('soc', 'batterySoc', '%', reading({ number: 64 }), 'Battery'),
  { ...source('kitchen', 'temperature', '°C', reading({ number: 27 }), 'Sturgel Kitchen'), provider: 'daikin',
    availability: 'Offline', offlineSince: '2026-11-30T07:15:00Z' } satisfies DashboardSource,
].map(item => [item.key, item] as const))

function tile(value: Partial<DashboardValue> & { sourceKey: string }, detailed = false) {
  const { container } = render(<MemoryRouter><DashboardTile value={{ id: 'v', label: null, ...value }} sources={sources} now={now}
    timeZone={sofia} propertyId={3} detailed={detailed} /></MemoryRouter>)
  return container.querySelector<HTMLElement>('.dash-tile')!
}

describe('DashboardTile variants', () => {
  it('value: one reading with its type icon, type colour and a fresh status dot', () => {
    const element = tile({ sourceKey: 'soc', label: 'Battery' })
    expect(element).toHaveAttribute('data-variant', 'value')
    expect(element.querySelector('.dash-tile-value')).toHaveTextContent('64%')
    expect(element).toHaveAttribute('data-tone', 'battery')
    expect(element.querySelector('.monitor-tile-icon')).toHaveAttribute('data-icon', 'battery')
    expect(screen.getByRole('img', { name: /^Онлайн, пресни данни/ })).toBeInTheDocument()
    expect(element).not.toHaveAttribute('data-stale')
  })

  it('sum: adds the sensors and shows the short-label breakdown', () => {
    const element = tile({ sourceKey: 'master', label: 'Load', variant: 'sum',
      parts: [{ sourceKey: 'master', label: 'M' }, { sourceKey: 'slave', label: 'S' }] })
    expect(element).toHaveAttribute('data-variant', 'sum')
    expect(element.querySelector('.dash-tile-value')).toHaveTextContent('671 W')
    expect(element.querySelector('.dash-tile-parts')).toHaveTextContent('M 287 · S 384')
    expect(element.querySelector('.dash-tile-value')!.getAttribute('title')).toContain('Growatt master + Growatt slave')
  })

  it('sum: a missing sensor makes the total partial and shows a dash for it', () => {
    const element = tile({ sourceKey: 'master', variant: 'sum', parts: [{ sourceKey: 'master', label: 'M' }, { sourceKey: 'gone', label: 'S' }] })
    expect(element.querySelector('.dash-tile-value')).toHaveTextContent('287 W')
    expect(element.querySelector('.dash-tile-parts')).toHaveTextContent('M 287 · S —')
    expect(element.querySelector('.dash-tile-value')!.getAttribute('title')).toContain('Partial: 1 of 2 sensors')
  })

  it('valueTarget: shows the reading and its target', () => {
    const element = tile({ sourceKey: 'room', label: 'Bedroom', variant: 'valueTarget', parts: [{ sourceKey: 'target', label: null }] })
    expect(element.querySelector('.dash-tile-value')).toHaveTextContent('20 °C')
    expect(element.querySelector('.dash-tile-target')).toHaveTextContent('target 16 °C')
    expect(element).toHaveAttribute('data-tone', 'temperature')
  })

  it('status: ON and OFF are coloured by state', () => {
    const on = tile({ sourceKey: 'heater', label: 'Emergency heating', variant: 'status' })
    expect(on).toHaveAttribute('data-state', 'on')
    expect(on.querySelector('.dash-tile-value')).toHaveTextContent('ON')
    expect(on.querySelector('.monitor-tile-icon')).not.toHaveAttribute('data-muted')
    const off = tile({ sourceKey: 'heaterOff', label: 'Emergency heating', variant: 'status' })
    expect(off).toHaveAttribute('data-state', 'off')
    expect(off.querySelector('.monitor-tile-icon')).toHaveAttribute('data-muted', 'true')
  })
})

describe('DashboardTile sizes and freshness', () => {
  it.each(['small', 'wide', 'large'] as const)('marks the %s size for the grid', size => {
    expect(tile({ sourceKey: 'soc', size })).toHaveAttribute('data-size', size)
  })

  it('defaults to a small value tile for a layout without tile settings', () => {
    const element = tile({ sourceKey: 'soc' })
    expect(element).toHaveAttribute('data-size', 'small')
    expect(element).toHaveAttribute('data-variant', 'value')
  })

  it('mutes a stale value and adds a “преди …” chip with the source and local time', () => {
    const element = tile({ sourceKey: 'old', label: 'Greenhouse' })
    expect(element).toHaveAttribute('data-stale', 'true')
    const chip = screen.getByText('преди 2 ч')
    expect(chip).toHaveAttribute('data-tone', 'warn')
    expect(chip.title).toBe(`Growatt · Greenhouse · Последни данни ${formatDateTime(new Date(now - 120 * 60000), sofia)}`)
    expect(chip.title).toContain('30.11.2026, 10:00')
    expect(chip.title).not.toMatch(/UTC|GMT/)
    expect(screen.getByRole('img', { name: /^Остарели данни/ })).toBeInTheDocument()
  })

  it('shows the source and local time under the value in the detailed view', () => {
    const element = tile({ sourceKey: 'room' }, true)
    expect(element.querySelector('.dash-tile-detail')).toHaveTextContent('Growatt · Bedroom AC · 11:59')
  })

  it('wraps a long label to two lines, then cuts it with an ellipsis and keeps the full label as its tooltip', () => {
    const label = 'Living room temperature next to the north window above the radiator'
    const element = tile({ sourceKey: 'room', label })
    const shown = element.querySelector<HTMLElement>('.dash-tile-label')!
    expect(shown).toHaveAttribute('title', label)
    const css = readFileSync('src/styles.css', 'utf8')
    const rule = /\.dash-tile-label \{([^}]*)\}/.exec(css)![1]
    expect(rule).toMatch(/-webkit-line-clamp: 2/)
    expect(rule).toMatch(/white-space: normal/)
    expect(rule).toMatch(/overflow: hidden/)
    // Each size has a fixed height, so a long label never grows the tile.
    expect(/\.dash-tile \{[^}]*height: var\(--tile-h\)/.test(css)).toBe(true)
    expect(/\.dash-tile\[data-size="large"\] \{[^}]*height: calc\(var\(--tile-h\) \* 2 \+ var\(--tile-gap\)\)/.test(css)).toBe(true)
  })
})

describe('DashboardTile offline device', () => {
  it('a fresh-looking value of an offline device is muted with a red dot and “Офлайн от <time>”', () => {
    const element = tile({ sourceKey: 'kitchen', label: 'Кухня клима t' })
    expect(element.querySelector('.dash-tile-value')).toHaveTextContent('27 °C')
    expect(element).toHaveAttribute('data-offline')
    expect(element).toHaveAttribute('data-stale')
    expect(screen.getByRole('img', { name: /^Офлайн/ })).toBeInTheDocument()
    expect(element.querySelector('.offline-chip')).toHaveTextContent('Офлайн от 09:15')
    expect(element.querySelector('.freshness-chip')).toBeNull()
    expect(element.getAttribute('title')).toContain('Офлайн (Sturgel Kitchen)')
  })

  it('an online stale value keeps the yellow “преди …” chip and no offline marker', () => {
    const element = tile({ sourceKey: 'old' })
    expect(element).not.toHaveAttribute('data-offline')
    expect(element.querySelector('.offline-chip')).toBeNull()
    expect(element.querySelector('.freshness-chip')).toHaveTextContent('преди 2 ч')
  })

  it('a sum with an offline sensor is marked offline', () => {
    const element = tile({ sourceKey: 'room', variant: 'sum', parts: [{ sourceKey: 'room', label: 'A' }, { sourceKey: 'kitchen', label: 'B' }] })
    expect(element).toHaveAttribute('data-offline')
    expect(element.querySelector('.offline-chip')).toHaveTextContent('Офлайн от 09:15')
  })
})
