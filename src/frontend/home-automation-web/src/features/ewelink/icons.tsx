import { Gauge, Thermometer, ToggleRight } from 'lucide-react'
import { Glyph, type GlyphProps } from '../TileIcon'
import { HeatPumpGlyph } from '../daikin/icons'

// Original glyphs in the lucide style (24×24, 2px round stroke, currentColor). Chosen by the device's icon setting, never its name.

/** An inverter box with a sine wave and an arrow pointing in (supply) or out (output). */
export function InverterGlyph({ direction, ...props }: GlyphProps & { direction: 'in' | 'out' }) {
  return <Glyph {...props}>
    <rect x="2" y="5" width="12" height="14" rx="2" /><path d="M5 12c1-2.5 2-2.5 3 0s2 2.5 3 0" />
    <path d="M16 12h6" />{direction === 'in' ? <path d="m19 9-3 3 3 3" /> : <path d="m19 9 3 3-3 3" />}
  </Glyph>
}

/** A water heater tank with a water line and a drop. */
export function BoilerGlyph(props: GlyphProps) {
  return <Glyph {...props}>
    <rect x="6" y="2" width="12" height="17" rx="5" /><path d="M6 10h12" /><path d="M9 19v3M15 19v3" />
    <path d="M12 12.5c-1 1.3-1.5 2-1.5 2.7a1.5 1.5 0 0 0 3 0c0-.7-.5-1.4-1.5-2.7Z" />
  </Glyph>
}

/** A cooker: hob with knobs above an oven window. */
export function CookerGlyph(props: GlyphProps) {
  return <Glyph {...props}>
    <rect x="3" y="3" width="18" height="18" rx="2" /><path d="M3 8h18" />
    <path d="M7 5.5h.01M12 5.5h.01M17 5.5h.01" /><rect x="7" y="11" width="10" height="7" rx="1" />
  </Glyph>
}

/** A pipe with a heating cable running along it. */
export function PipeHeaterGlyph(props: GlyphProps) {
  return <Glyph {...props}>
    <path d="M2 8h20M2 18h20" /><path d="m3 13 2-2 2 2 2-2 2 2 2-2 2 2 2-2 2 2 2-2" />
  </Glyph>
}

export const deviceIconLabels: Record<string, string> = {
  inverterIn: 'Вход на инвертор', inverterOut: 'Изход на инвертор', boiler: 'Бойлер', heatPump: 'Термопомпа', cooker: 'Котлон/фурна',
  pipeHeater: 'Нагревател за тръба', relay: 'Реле', thermostat: 'Термостат', sensor: 'Сензор',
}

/** The icon for a device kind from its setting; unknown kinds fall back to a generic relay or sensor. */
export function DeviceKindIcon({ kind, size = 20 }: { kind: string | null | undefined; size?: number }) {
  switch (kind) {
    case 'inverterIn': return <InverterGlyph direction="in" size={size} aria-hidden />
    case 'inverterOut': return <InverterGlyph direction="out" size={size} aria-hidden />
    case 'boiler': return <BoilerGlyph size={size} aria-hidden />
    case 'heatPump': return <HeatPumpGlyph size={size} aria-hidden />
    case 'cooker': return <CookerGlyph size={size} aria-hidden />
    case 'pipeHeater': return <PipeHeaterGlyph size={size} aria-hidden />
    case 'thermostat': return <Thermometer size={size} aria-hidden />
    case 'sensor': return <Gauge size={size} aria-hidden />
    default: return <ToggleRight size={size} aria-hidden />
  }
}
