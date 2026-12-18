import type { CSSProperties, ReactNode } from 'react'
import { Link } from 'react-router'
import { Target } from 'lucide-react'
import { formatDateTime, formatWhen } from '../../shared/dates'
import { FreshnessChip, OfflineChip, StatusDot, type StatusTone } from '../../shared/Freshness'
import type { DashboardSource, DashboardValue } from '../../shared/types'
import { metricLabels } from '../Devices'
import { getTileIcon } from '../dashboardTileIcons'
import { TileIcon } from '../TileIcon'
import {
  formatNumber, freshnessLabels, originOf, provenanceLabels, resolveReading, routeOf, tileSize, tileVariant, unavailableLabels, withUnit,
  worstTier, type FreshnessTier, type ResolvedReading,
} from './model'

/**
 * One dashboard tile. Variants: value (one reading), sum (several sensors added up, with a breakdown), valueTarget (a reading and
 * its target) and status (on/off coloured by state). Sizes: small 1×1, wide 2×1, large 2×2, each with a fixed height; long labels
 * end in “…” with the full label as a tooltip. Every tile has a status dot; a stale value (60 minutes or older) is muted with a
 * “преди …” chip. The value colour follows the measurement type (the same tone as its icon), never freshness.
 */
export function DashboardTile({ value, sources, now, timeZone, propertyId, detailed, preview = false }: {
  value: DashboardValue; sources: ReadonlyMap<string, DashboardSource>; now: number; timeZone: string; propertyId: number
  detailed: boolean; preview?: boolean
}) {
  const variant = tileVariant(value)
  const size = tileSize(value)
  const main = resolveReading(value.sourceKey, sources, now)
  const parts = variant === 'sum' ? (value.parts ?? []).map(part => resolveReading(part.sourceKey, sources, now)) : []
  const target = variant === 'valueTarget' && value.parts?.[0] ? resolveReading(value.parts[0].sourceKey, sources, now) : null

  let text = main.text
  let tier: FreshnessTier = main.tier
  let observedAt = main.observedAt
  let shownNumber = main.number
  let summaryNote: string | null = null
  let typeSource = main.source
  let breakdown: string | null = null
  if (variant === 'sum') {
    typeSource = parts.find(part => part.source)?.source
    const unit = typeSource?.unit ?? null
    const sameUnit = parts.every(part => !part.source || part.source.unit === unit)
    const counted = parts.filter(part => part.tier !== 'missing' && part.number !== null)
    const total = sameUnit && counted.length ? counted.reduce((sum, part) => sum + part.number!, 0) : null
    text = total === null ? '—' : withUnit(total, unit)
    shownNumber = total
    tier = counted.length ? worstTier(counted.map(part => part.tier)) : 'missing'
    observedAt = oldest(counted)
    summaryNote = !sameUnit ? 'The sensors report different units.'
      : counted.length && counted.length < parts.length ? `Partial: ${counted.length} of ${parts.length} sensors have a reading.` : null
    breakdown = parts.map((part, index) =>
      `${value.parts?.[index]?.label || part.source?.deviceName || `#${index + 1}`} ${part.number !== null && part.tier !== 'missing'
        ? formatNumber(part.number) : '—'}`).join(' · ')
  }
  // An offline device (the server's shared availability rule) is muted with a red dot and “Офлайн от …”, whatever the age of its
  // last reading: a provider can keep returning cached values of a disconnected unit (ONECTA). Old values get the yellow chip.
  const offlineSource = variant === 'sum'
    ? parts.find(part => part.source?.availability === 'Offline')?.source : main.source?.availability === 'Offline' ? main.source : undefined
  const offline = !!offlineSource && tier !== 'missing'
  const stale = tier === 'old'
  const dot: StatusTone = tier === 'missing' || offline ? 'offline' : stale ? 'stale' : 'ok'
  const label = value.label || (typeSource ? metricLabels[typeSource.metric] : 'Measurement')
  const origin = variant === 'sum'
    ? [...new Set(parts.map(part => part.source?.deviceName).filter(Boolean))].join(' + ')
    : originOf(main.source)
  const unavailable = variant === 'sum' ? 'No sensor of this sum has a valid dated reading.'
    : !main.source ? 'The source is no longer available for this property.'
      : main.source.status ? unavailableLabels[main.source.status] : 'No valid dated reading is available.'
  const summary = tier === 'missing' ? unavailable
    : [offline ? `Офлайн (${offlineSource!.deviceName})` : null, freshnessLabels[tier], summaryNote].filter(Boolean).join(' ')
  const provenance = variant !== 'sum' && main.reading && tier !== 'missing' ? provenanceLabels[main.reading.provenance] : undefined
  const tooltip = [origin, summary, observedAt && formatDateTime(observedAt, timeZone), provenance].filter(Boolean).join(' · ')
  const flag = variant === 'sum' ? null : main.flag
  const icon = getTileIcon({ metric: typeSource?.metric, unit: typeSource?.unit, number: tier === 'missing' ? null : shownNumber,
    flag: tier === 'missing' ? null : flag })
  const fixed = tier !== 'missing' && !stale && !offline && value.colorMode === 'fixed' && /^#[0-9a-f]{6}$/i.test(value.customColor ?? '')
  const route = preview ? undefined : routeOf(main.source, propertyId)
  const simulated = main.source?.provider === 'simulator'

  const contents: ReactNode = <>
    <span className="dash-tile-head">
      <TileIcon model={icon} />
      <span className="dash-tile-label" title={label}>{label}{simulated && ' (simulated)'}</span>
      <StatusDot tone={dot} at={observedAt} timeZone={timeZone} />
    </span>
    <span className="dash-tile-main">
      <strong className="dash-tile-value" title={tooltip} style={fixed ? { color: value.customColor! } as CSSProperties : undefined}>{text}</strong>
      {offline ? <OfflineChip since={offlineSource!.offlineSince} timeZone={timeZone} now={now} detail={origin} />
        : stale && <FreshnessChip at={observedAt} timeZone={timeZone} now={now} source={origin} />}
    </span>
    {target && <span className="dash-tile-target" data-stale={target.tier === 'old' || undefined}>
      <Target size={14} aria-hidden />target {target.text}</span>}
    {breakdown && <span className="dash-tile-parts" title={breakdown}>{breakdown}</span>}
    <span className={detailed ? 'dash-tile-detail' : 'sr-only'}>{origin && <>{origin} · </>}{observedAt
      ? <time dateTime={observedAt} title={formatDateTime(observedAt, timeZone)}>{formatWhen(observedAt, timeZone, now)}</time>
      : summary}</span>
  </>
  const attributes = {
    className: route ? 'dash-tile dash-tile-link' : 'dash-tile', 'data-variant': variant, 'data-size': size, 'data-tone': icon.tone,
    'data-stale': stale || offline || undefined, 'data-offline': offline || undefined, 'data-missing': tier === 'missing' || undefined,
    'data-state': variant === 'status' ? flag === true ? 'on' : flag === false ? 'off' : undefined : undefined,
  }
  return route
    // The link is named by its visible text (WCAG 2.5.3, label in name), with the destination before it and the freshness after it
    // for screen readers only (without a time, the detail line already gives the summary).
    ? <Link {...attributes} to={route} title={tooltip}><span className="sr-only">Open {main.source?.deviceName} for </span>{contents}
      {observedAt && <span className="sr-only">. {summary}</span>}</Link>
    : <div {...attributes} title={tooltip}>{contents}</div>
}

function oldest(readings: ResolvedReading[]) {
  return readings.filter(item => item.observedAt && item.at !== null).sort((a, b) => a.at! - b.at!)[0]?.observedAt ?? null
}
