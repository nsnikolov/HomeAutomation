import { AirVent, CircuitBoard } from 'lucide-react'
import { Glyph, thermometerBody, type GlyphProps } from '../TileIcon'
import type { TuyaKind } from './model'

// Original glyphs in the lucide style (24×24, 2px round stroke, currentColor). Decorative: the device name is the label.

/** A thermometer with a water drop: a temperature and humidity sensor. */
export function ClimateSensorGlyph(props: GlyphProps) {
  return <Glyph {...props}>
    <path d={thermometerBody} /><path d="M18 9c-1.6 2-2.5 3.3-2.5 4.5a2.5 2.5 0 0 0 5 0c0-1.2-.9-2.5-2.5-4.5Z" />
  </Glyph>
}

/** A thermostatic radiator valve: a ribbed head on a valve body over the pipe. */
export function RadiatorValveGlyph(props: GlyphProps) {
  return <Glyph {...props}>
    <rect x="8" y="2" width="8" height="11" rx="3" /><path d="M8 6h8M8 9.5h8" /><path d="M10 13v3M14 13v3" />
    <rect x="2" y="16" width="20" height="5" rx="1" />
  </Glyph>
}

/** An infrared remote control with signal arcs above it. */
export function RemoteGlyph(props: GlyphProps) {
  return <Glyph {...props}>
    <rect x="8" y="8" width="8" height="14" rx="2" /><path d="M12 12h.01M10.5 15.5h.01M13.5 15.5h.01M10.5 18.5h.01M13.5 18.5h.01" />
    <path d="M9.5 5a4 4 0 0 1 5 0" /><path d="M7 2.5a8 8 0 0 1 10 0" />
  </Glyph>
}

export function TuyaKindIcon({ kind, size = 20 }: { kind: TuyaKind; size?: number }) {
  switch (kind) {
    case 'sensor': return <ClimateSensorGlyph size={size} aria-hidden />
    case 'trv': return <RadiatorValveGlyph size={size} aria-hidden />
    case 'remote': return <RemoteGlyph size={size} aria-hidden />
    case 'airConditioner': return <AirVent size={size} aria-hidden />
    default: return <CircuitBoard size={size} aria-hidden />
  }
}
