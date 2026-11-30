import { Droplet, Fan, LoaderCircle, Moon, Snowflake, Sun } from 'lucide-react'
import type { ReactNode } from 'react'
import { Glyph, type GlyphProps } from '../TileIcon'
import type { FanChoice } from './model'

// Original glyphs in the lucide style (24×24, 2px round stroke). Not derived from Daikin artwork.

/** An outdoor heat-pump unit: casing, fan ring and grille. */
export function HeatPumpGlyph(props: GlyphProps) {
  return <Glyph {...props}>
    <rect x="2" y="5" width="20" height="13" rx="2" /><circle cx="9" cy="11.5" r="4" /><circle cx="9" cy="11.5" r="1" />
    <path d="M16 9h3M16 11.5h3M16 14h3M5 18v2M19 18v2" />
  </Glyph>
}

/** “A” in a rounded square, for the automatic operating mode. */
export function AutoModeGlyph(props: GlyphProps) {
  return <Glyph {...props}><rect x="3" y="3" width="18" height="18" rx="4" /><path d="m8.5 16.5 3.5-9 3.5 9" /><path d="M9.8 13.5h4.4" /></Glyph>
}

/** Signal-strength bars: `level` of `levels` filled, at most five drawn. */
export function FanLevelGlyph({ level, levels, ...props }: GlyphProps & { level: number; levels: number }) {
  const bars = Math.max(1, Math.min(5, levels))
  const filled = Math.round(Math.min(Math.max(level, 0), levels) / levels * bars)
  return <Glyph {...props}>
    {Array.from({ length: bars }, (_, index) => {
      const x = 4 + index * (16 / Math.max(1, bars - 1))
      const top = 19 - (index + 1) * (14 / bars)
      return <path key={index} d={`M${x.toFixed(2)} 20V${top.toFixed(2)}`} data-filled={index < filled || undefined}
        opacity={index < filled ? 1 : .3} />
    })}
  </Glyph>
}

export function Spinner({ size = 18 }: { size?: number }) {
  return <LoaderCircle size={size} className="daikin-spinner" aria-hidden />
}

export function ModeIcon({ mode, size = 18 }: { mode: string | null | undefined; size?: number }) {
  const Icon = mode === 'heating' ? Sun : mode === 'cooling' ? Snowflake : mode === 'dry' ? Droplet : mode === 'fanOnly' ? Fan
    : mode === 'auto' ? AutoModeGlyph : null
  return Icon ? <Icon size={size} aria-hidden /> : <AutoModeGlyph size={size} aria-hidden opacity={.5} />
}

export function FanIcon({ choice, size = 18 }: { choice: FanChoice | null; size?: number }): ReactNode {
  if (choice?.kind === 'quiet') return <Moon size={size} aria-hidden />
  // The “A” is CSS generated content, so it never enters the control's text or accessible name.
  if (choice?.kind === 'auto') return <span className="daikin-fan-auto" aria-hidden><Fan size={size} /></span>
  if (choice?.kind === 'fixed' && choice.level !== undefined && choice.levels)
    return <span className="daikin-fan-fixed" aria-hidden><Fan size={size} /><FanLevelGlyph size={size} level={choice.level} levels={choice.levels} /></span>
  return <Fan size={size} aria-hidden />
}
