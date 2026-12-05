/**
 * The two shares every page shows the same way (the server computes them with the same formulas in EnergyReportMath):
 * - „Дял на солара“ = PV produced ÷ consumption, at most 100 %;
 * - „Без внос от мрежата“ = (consumption − grid import) ÷ consumption: solar and the battery together.
 */
export const solarShareLabel = 'Дял на солара'
export const solarShareFormula = 'Произведено от солар ÷ консумация, най-много 100 %'
export const gridIndependenceLabel = 'Без внос от мрежата'
export const gridIndependenceFormula = '(консумация − внос от мрежата) ÷ консумация'

/** Percent 0–100, or null when consumption is unknown or zero. */
export function solarSharePercent(pv: number | null | undefined, consumption: number | null | undefined) {
  if (pv == null || consumption == null || !Number.isFinite(pv) || !Number.isFinite(consumption) || consumption <= 0) return null
  return Math.min(100, Math.max(0, pv / consumption * 100))
}

/** Percent 0–100, or null when consumption or import is unknown. */
export function gridIndependencePercent(consumption: number | null | undefined, gridImport: number | null | undefined) {
  if (consumption == null || gridImport == null || !Number.isFinite(consumption) || !Number.isFinite(gridImport) || consumption <= 0) return null
  return Math.min(100, Math.max(0, (1 - gridImport / consumption) * 100))
}
