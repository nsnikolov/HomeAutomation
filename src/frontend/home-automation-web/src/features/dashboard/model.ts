import { useEffect, useState } from 'react'
import type { DashboardReading, DashboardSource, DashboardTileSize, DashboardTileVariant, DashboardValue } from '../../shared/types'
import { displayNumber } from '../../shared/utils'

/** The dashboard snapshot's query key (layout and readings of one property). */
export const dashboardKey = (id: number) => ['property', id, 'dashboard'] as const

export const providerNames: Record<DashboardSource['provider'], string> = {
  growatt: 'Growatt', daikin: 'Daikin ONECTA', ewelink: 'eWeLink', tuya: 'Smart Life / Tuya', simulator: 'Simulator (simulated)',
  logical: 'Logical device',
}
export const unavailableLabels: Record<NonNullable<DashboardSource['status']>, string> = {
  unsupported: 'The current device does not report this measurement.',
  unassigned: 'No physical device is currently assigned.',
  ambiguous: 'Several endpoints of the current device report this measurement.',
  archived: 'The logical device is archived.',
}
export const freshnessLabels = {
  fresh: 'Under 5 minutes old', aging: '5 to under 60 minutes old', old: '60 minutes or older', missing: 'Unavailable',
}
export const provenanceLabels = { provider: 'Provider observation', serverReceived: 'Server received', simulated: 'Simulated observation' }
export type FreshnessTier = keyof typeof freshnessLabels

/** Under 5 minutes is fresh, under 60 aging, 60 minutes or more old. Old values are stale: muted with a “преди …” chip. */
const freshnessSteps = [0, 5 * 60000, 60 * 60000]
const timestampWithOffset = /^(\d{4}-(?:0[1-9]|1[0-2])-(?:0[1-9]|[12]\d|3[01]))T(?:[01]\d|2[0-3]):[0-5]\d:[0-5]\d(?:\.\d{1,7})?(?:Z|[+-](?:[01]\d|2[0-3]):[0-5]\d)$/
const numeric = new Intl.NumberFormat(undefined, { maximumFractionDigits: 20 })

export const tileVariants: readonly (readonly [DashboardTileVariant, string])[] = [
  ['value', 'Value'], ['sum', 'Sum of sensors'], ['valueTarget', 'Value with target'], ['status', 'On/off status'],
]
export const tileSizes: readonly (readonly [DashboardTileSize, string])[] = [
  ['small', 'Small (1×1)'], ['wide', 'Wide (2×1)'], ['large', 'Large (2×2)'],
]
export const tileVariant = (value: DashboardValue): DashboardTileVariant => value.variant ?? 'value'
export const tileSize = (value: DashboardValue): DashboardTileSize => value.size ?? 'small'

function observationTime(reading: DashboardReading | null | undefined) {
  if (!reading || typeof reading.observedAt !== 'string') return null
  const validValue = reading.number !== null ? Number.isFinite(reading.number)
    : typeof reading.flag === 'boolean' || (typeof reading.code === 'string' && reading.code.trim() !== '')
  const match = validValue && timestampWithOffset.exec(reading.observedAt)
  if (!match) return null
  const date = new Date(`${match[1]}T00:00:00Z`)
  if (Number.isNaN(date.getTime()) || date.toISOString().slice(0, 10) !== match[1]) return null
  const instant = Date.parse(reading.observedAt)
  return Number.isFinite(instant) ? instant : null
}

function freshnessAt(at: number | null, now: number): FreshnessTier {
  if (at === null) return 'missing'
  const age = now - at
  if (!Number.isFinite(age) || age < 0) return 'missing'
  return age < freshnessSteps[1] ? 'fresh' : age < freshnessSteps[2] ? 'aging' : 'old'
}

export function dashboardFreshness(reading: DashboardReading | null | undefined, now: number) {
  const at = observationTime(reading)
  return { at, tier: freshnessAt(at, now) }
}

/** A clock that ticks exactly when a shown reading crosses a freshness step, without telemetry or a refetch. */
export function useDashboardTime(sources: readonly DashboardSource[]) {
  const [now, setNow] = useState(Date.now)
  useEffect(() => {
    let timer: ReturnType<typeof setTimeout> | undefined
    function tick() {
      clearTimeout(timer)
      const current = Date.now()
      setNow(current)
      let next = Number.POSITIVE_INFINITY
      for (const source of sources) {
        const at = observationTime(source.reading)
        if (at === null) continue
        for (const step of freshnessSteps) if (at + step > current) next = Math.min(next, at + step)
      }
      if (Number.isFinite(next)) timer = setTimeout(tick, Math.min(next - current, 2147483647))
    }
    tick()
    document.addEventListener('visibilitychange', tick)
    window.addEventListener('focus', tick)
    return () => {
      clearTimeout(timer)
      document.removeEventListener('visibilitychange', tick)
      window.removeEventListener('focus', tick)
    }
  }, [sources])
  return now
}

/** One source as a tile shows it: its formatted value, the number for sums, and its freshness. */
export type ResolvedReading = {
  source?: DashboardSource; reading: DashboardReading | null; observedAt: string | null; at: number | null; tier: FreshnessTier
  text: string; number: number | null; flag: boolean | null
}

export const withUnit = (value: number, unit: string | null | undefined) =>
  numeric.format(value) + (unit === '%' ? '%' : unit ? ` ${unit}` : '')
export const formatNumber = (value: number) => numeric.format(value)

export function resolveReading(key: string, sources: ReadonlyMap<string, DashboardSource>, now: number): ResolvedReading {
  const source = sources.get(key)
  const reading = source?.reading ?? null
  const { at, tier } = dashboardFreshness(reading, now)
  if (!reading || at === null || tier === 'missing')
    return { source, reading, observedAt: null, at: null, tier: 'missing', text: '—', number: null, flag: null }
  const shown = reading.number !== null && source ? displayNumber(source.metric, reading.number) : reading.number
  const text = reading.number !== null ? shown === null ? 'Invalid' : withUnit(shown, source?.unit)
    : reading.flag !== null ? (reading.flag ? 'ON' : 'OFF') : reading.code!
  return { source, reading, observedAt: reading.observedAt, at, tier, text, number: reading.number !== null ? shown : null, flag: reading.flag }
}

const tierRank: Record<FreshnessTier, number> = { fresh: 0, aging: 1, old: 2, missing: 3 }
export const worstTier = (tiers: FreshnessTier[]) => tiers.reduce<FreshnessTier>((worst, tier) => tierRank[tier] > tierRank[worst] ? tier : worst, 'fresh')

/** Where a reading comes from, as tooltips and the detailed view name it. */
export function originOf(source: DashboardSource | undefined) {
  if (!source) return ''
  const physical = source.physicalProvider && source.physicalProvider in providerNames
    ? providerNames[source.physicalProvider as DashboardSource['provider']] : null
  return source.provider === 'logical'
    ? [source.deviceName, source.channel, physical].filter(Boolean).join(' · ')
    : `${providerNames[source.provider]} · ${source.deviceName}`
}

/** A same-property route for a source, or undefined when the route is missing or points elsewhere. */
export function routeOf(source: DashboardSource | undefined, propertyId: number) {
  if (!source) return undefined
  const base = `/properties/${propertyId}`
  const safe = source.provider === 'simulator'
    ? /^\d+$/.test(source.deviceId) && source.route === `${base}/devices/${source.deviceId}`
    : source.provider === 'logical'
      ? source.route === `${base}/devices` || ['growatt', 'daikin', 'ewelink', 'tuya'].some(item => source.route === `${base}/${item}`) ||
        (source.route.startsWith(`${base}/devices/`) && /^\d+$/.test(source.route.slice(`${base}/devices/`.length)))
      : ['growatt', 'daikin', 'ewelink', 'tuya'].includes(source.provider) && source.route === `${base}/${source.provider}`
  return safe ? source.route : undefined
}

/** Every source key a tile reads: its own and its extra sensors. */
export const tileKeys = (value: DashboardValue) => [value.sourceKey, ...(value.parts ?? []).map(part => part.sourceKey)]
