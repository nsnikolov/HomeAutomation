import type { ReactElement, SVGProps } from 'react'
import {
  ArrowLeftRight, BatteryCharging, CircleDot, Droplet, Fan, Gauge, Heater, PlugZap, SlidersHorizontal, SolarPanel,
  Thermometer, ThermometerSun, TriangleAlert, UtilityPole, Zap, type LucideIcon,
} from 'lucide-react'
import type { TileIcon as TileIconModel, TileIconId } from './dashboardTileIcons'

// Original glyphs drawn to match lucide: 24×24 viewBox, 2px round stroke, currentColor.
export type GlyphProps = SVGProps<SVGSVGElement> & { size?: number }
export function Glyph({ size = 18, children, ...props }: GlyphProps) {
  return <svg xmlns="http://www.w3.org/2000/svg" width={size} height={size} viewBox="0 0 24 24" fill="none"
    stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" {...props}>{children}</svg>
}
export const thermometerBody = 'M10 4v10.54a4 4 0 1 1-4 0V4a2 2 0 0 1 4 0Z'

export function WaterThermometerGlyph(props: GlyphProps) {
  return <Glyph {...props}><path d={thermometerBody} /><path d="M14 9q2-2 4 0t4 0" /><path d="M14 14q2-2 4 0t4 0" /></Glyph>
}
export function TargetThermometerGlyph(props: GlyphProps) {
  return <Glyph {...props}><path d={thermometerBody} /><circle cx="17.5" cy="8.5" r="4" /><circle cx="17.5" cy="8.5" r=".75" /></Glyph>
}
export function VoltageGlyph(props: GlyphProps) {
  return <Glyph {...props}><circle cx="12" cy="12" r="10" /><path d="m8.5 8 3.5 8 3.5-8" /></Glyph>
}
export function CurrentGlyph(props: GlyphProps) {
  return <Glyph {...props}><circle cx="12" cy="12" r="10" /><path d="m8.5 16.5 3.5-9 3.5 9" /><path d="M9.8 13.5h4.4" /></Glyph>
}
function SineGlyph(props: GlyphProps) {
  return <Glyph {...props}><path d="M2 12c1.7-5 3.3-7.5 5-7.5S10.3 7 12 12s3.3 7.5 5 7.5 3.3-2.5 5-7.5" /></Glyph>
}
/** Battery outline whose inner bar follows the charge (0–1); no bar without a valid reading. */
export function BatteryLevelGlyph({ level, ...props }: GlyphProps & { level: number | null | undefined }) {
  const width = level ? Math.max(1, Math.round(level * 110) / 10) : 0
  return <Glyph {...props}>
    <rect x="2" y="7" width="16" height="10" rx="2" /><path d="M22 11v2" />
    {width > 0 && <rect data-battery-fill x="5" y="10" width={width} height="4" rx=".5" fill="currentColor" stroke="none" />}
  </Glyph>
}

const glyphs: Record<Exclude<TileIconId, 'battery'>, LucideIcon | ((props: GlyphProps) => ReactElement)> = {
  thermometer: Thermometer, thermometerOutdoor: ThermometerSun, thermometerWater: WaterThermometerGlyph,
  targetTemperature: TargetThermometerGlyph, heater: Heater, solar: SolarPanel, power: Zap, energy: PlugZap,
  load: Gauge, grid: UtilityPole, frequency: SineGlyph, inverterInOut: ArrowLeftRight, batteryFlow: BatteryCharging,
  voltage: VoltageGlyph, current: CurrentGlyph, humidity: Droplet, fan: Fan, mode: SlidersHorizontal,
  warning: TriangleAlert, neutral: CircleDot,
}

/** A decorative tone badge; the tile's text label stays the accessible name. */
export function TileIcon({ model }: { model: TileIconModel }) {
  const Icon = model.icon === 'battery' ? null : glyphs[model.icon]
  return <span className="monitor-tile-icon" data-tone={model.tone} data-icon={model.icon}
    data-muted={model.active === false || undefined} aria-hidden="true">
    {Icon ? <Icon size={18} aria-hidden /> : <BatteryLevelGlyph size={18} level={model.level} aria-hidden />}
  </span>
}
