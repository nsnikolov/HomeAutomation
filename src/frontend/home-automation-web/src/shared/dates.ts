// One date and time format for the whole app, always in the property time zone and never with “UTC” or “GMT+2”:
// “30.11.2026, 13:35”, “13:35” for today, “30.11.2026” for dates and “преди 5 мин” for ages.

type Parts = { year: string; month: string; day: string; hour: string; minute: string; second: string }
type Value = string | number | Date | null | undefined

const formatters = new Map<string, Intl.DateTimeFormat>()

function parts(value: Value, timeZone: string): Parts | null {
  if (value === null || value === undefined || value === '') return null
  const date = value instanceof Date ? value : new Date(value)
  if (Number.isNaN(date.getTime())) return null
  let formatter = formatters.get(timeZone)
  if (!formatter) {
    // en-GB with explicit fields gives zero-padded, 24-hour numbers in every browser; the separators are added below.
    formatter = new Intl.DateTimeFormat('en-GB', { timeZone, year: 'numeric', month: '2-digit', day: '2-digit',
      hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23' })
    formatters.set(timeZone, formatter)
  }
  const result = { year: '', month: '', day: '', hour: '', minute: '', second: '' }
  for (const part of formatter.formatToParts(date)) if (part.type in result) result[part.type as keyof Parts] = part.value
  return result
}

/** “30.11.2026, 13:35” in the property zone; “—” for a missing or invalid value. */
export function formatDateTime(value: Value, timeZone: string, { seconds = false } = {}) {
  const p = parts(value, timeZone)
  return p ? `${p.day}.${p.month}.${p.year}, ${p.hour}:${p.minute}${seconds ? `:${p.second}` : ''}` : '—'
}

/** “13:35” in the property zone. */
export function formatTime(value: Value, timeZone: string, { seconds = false } = {}) {
  const p = parts(value, timeZone)
  return p ? `${p.hour}:${p.minute}${seconds ? `:${p.second}` : ''}` : '—'
}

/** “30.11.2026” in the property zone. */
export function formatDate(value: Value, timeZone: string) {
  const p = parts(value, timeZone)
  return p ? `${p.day}.${p.month}.${p.year}` : '—'
}

/** The calendar day of a moment in the property zone, as “2026-11-30” (the value a date field holds); '' when invalid. */
export function localCalendarDay(value: Value, timeZone: string) {
  const p = parts(value, timeZone)
  return p ? `${p.year}-${p.month}-${p.day}` : ''
}

/** The UTC instant of a wall-clock time (“2026-11-30”, “00:00”) in the property zone, the earlier one in a repeated hour. */
export function zonedInstant(date: string, time: string, timeZone: string): Date | null {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(date)
  const clock = /^(\d{2}):(\d{2})(?::(\d{2}))?$/.exec(time)
  if (!match || !clock) return null
  const [year, month, day] = match.slice(1).map(Number)
  const [hour, minute, second = 0] = clock.slice(1).map(value => Number(value ?? 0))
  const wall = Date.UTC(year, month - 1, day, hour, minute, second)
  const check = new Date(wall)
  if (check.getUTCMonth() !== month - 1 || check.getUTCDate() !== day || hour > 23 || minute > 59 || second > 59) return null
  const offset = (instant: number) => {
    const p = parts(instant, timeZone)!
    return Date.UTC(+p.year, +p.month - 1, +p.day, +p.hour, +p.minute, +p.second) - Math.floor(instant / 1000) * 1000
  }
  const offsets = [...new Set([offset(wall - 86_400_000), offset(wall), offset(wall + 86_400_000)])]
  const exact = offsets.map(value => wall - value).filter(instant => offset(instant) === wall - instant)
  // A time inside the spring-forward gap does not exist; it is read with the earlier offset, so it lands just after the gap.
  return new Date(exact.length > 0 ? Math.min(...exact) : wall - Math.min(...offsets))
}

/** “30.11, 13:35” for chart axes, where the year is clear from the range. */
export function formatDayTime(value: Value, timeZone: string) {
  const p = parts(value, timeZone)
  return p ? `${p.day}.${p.month}, ${p.hour}:${p.minute}` : '—'
}

/** “13:35” when the moment is today in the property zone, otherwise “30.11.2026, 13:35”. */
export function formatWhen(value: Value, timeZone: string, now: Value = Date.now()) {
  const p = parts(value, timeZone)
  const today = parts(now, timeZone)
  if (!p) return '—'
  return today && p.year === today.year && p.month === today.month && p.day === today.day
    ? `${p.hour}:${p.minute}` : formatDateTime(value, timeZone)
}

/** A calendar date without a zone (“2026-11-30”) as “30.11.2026”. */
export function formatCalendarDate(date: string) {
  const match = /^(\d{4})-(\d{2})-(\d{2})/.exec(date)
  return match ? `${match[3]}.${match[2]}.${match[1]}` : date
}

/** A calendar month (“2026-11”) as “11.2026”. */
export function formatCalendarMonth(month: string) {
  const match = /^(\d{4})-(\d{2})/.exec(month)
  return match ? `${match[2]}.${match[1]}` : month
}

/** Short Bulgarian age: “преди 5 мин”, “преди 2 ч”, “преди 3 дни”; null for a missing or invalid value. */
export function formatRelative(value: Value, now: number = Date.now()) {
  const time = value instanceof Date ? value.getTime() : typeof value === 'number' ? value : value ? Date.parse(value) : Number.NaN
  if (!Number.isFinite(time)) return null
  const minutes = Math.max(0, Math.floor((now - time) / 60000))
  if (minutes < 60) return `преди ${minutes} мин`
  const hours = Math.floor(minutes / 60)
  return hours < 48 ? `преди ${hours} ч` : `преди ${Math.floor(hours / 24)} дни`
}

/** Like {@link formatRelative}, with seconds under a minute: “преди 20 s”, “преди 6 мин”. */
export function formatAge(value: Value, now: number = Date.now()) {
  const time = value instanceof Date ? value.getTime() : typeof value === 'number' ? value : value ? Date.parse(value) : Number.NaN
  if (!Number.isFinite(time)) return null
  const seconds = Math.max(0, Math.floor((now - time) / 1000))
  return seconds < 60 ? `преди ${seconds} s` : formatRelative(time, now)
}

/** “30.11.2026” ⇄ “2026-11-30” for the date fields; null when the text is not a real dd.mm.yyyy date. */
export function parseDisplayDate(text: string) {
  const match = /^\s*(\d{1,2})\.(\d{1,2})\.(\d{4})\s*$/.exec(text)
  if (!match) return null
  const [day, month, year] = [Number(match[1]), Number(match[2]), Number(match[3])]
  const date = new Date(Date.UTC(year, month - 1, day))
  if (date.getUTCFullYear() !== year || date.getUTCMonth() !== month - 1 || date.getUTCDate() !== day) return null
  return `${year}-${String(month).padStart(2, '0')}-${String(day).padStart(2, '0')}`
}

/** “30.11.2026 13:35” ⇄ “2026-11-30T13:35” (a wall-clock value without a zone); null when invalid. */
export function parseDisplayDateTime(text: string) {
  const match = /^\s*(\S+)\s+(\d{1,2}):(\d{2})\s*$/.exec(text)
  const date = match && parseDisplayDate(match[1])
  if (!match || !date || Number(match[2]) > 23 || Number(match[3]) > 59) return null
  return `${date}T${match[2].padStart(2, '0')}:${match[3]}`
}

/** “2026-11-30” or “2026-11-30T13:35” as the text a date field shows. */
export function displayLocalValue(value: string) {
  const match = /^(\d{4})-(\d{2})-(\d{2})(?:T(\d{2}):(\d{2}))?/.exec(value)
  if (!match) return ''
  return `${match[3]}.${match[2]}.${match[1]}${match[4] ? ` ${match[4]}:${match[5]}` : ''}`
}
