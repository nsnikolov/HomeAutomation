import { describe, expect, it } from 'vitest'
import {
  displayLocalValue, formatCalendarDate, formatCalendarMonth, formatDate, formatDateTime, formatDayTime, formatRelative, formatTime,
  formatWhen, localCalendarDay, parseDisplayDate, parseDisplayDateTime, zonedInstant,
} from './dates'

const sofia = 'Europe/Sofia'

describe('date helpers', () => {
  it('formats in the property zone as 30.11.2026, 13:35 without UTC or an offset', () => {
    const at = '2026-11-30T11:35:00Z'
    expect(formatDateTime(at, sofia)).toBe('30.11.2026, 13:35')
    expect(formatTime(at, sofia)).toBe('13:35')
    expect(formatDate(at, sofia)).toBe('30.11.2026')
    expect(formatDayTime(at, sofia)).toBe('30.11, 13:35')
    expect(formatDateTime(at, 'UTC')).toBe('30.11.2026, 11:35')
    expect(formatDateTime(at, sofia, { seconds: true })).toBe('30.11.2026, 13:35:00')
    for (const text of [formatDateTime(at, sofia), formatTime(at, sofia), formatWhen(at, sofia)])
      expect(text).not.toMatch(/UTC|GMT|Z\b|\+0|AM|PM/)
  })

  it('shows only the time for today in the property zone', () => {
    const now = Date.parse('2026-11-30T20:00:00Z')
    expect(formatWhen('2026-11-30T11:35:00Z', sofia, now)).toBe('13:35')
    expect(formatWhen('2026-11-29T11:35:00Z', sofia, now)).toBe('29.11.2026, 13:35')
    // 22:30 UTC on 30 Nov is already 1 December in Sofia: not today any more.
    expect(formatWhen('2026-11-30T22:30:00Z', sofia, now)).toBe('01.12.2026, 00:30')
  })

  it('follows the daylight-saving changes of the property zone', () => {
    // Spring: 03:00 EET jumps to 04:00 EEST on 29 March 2026.
    expect(formatTime('2026-03-29T00:30:00Z', sofia)).toBe('02:30')
    expect(formatTime('2026-03-29T01:30:00Z', sofia)).toBe('04:30')
    // Autumn: 04:00 EEST falls back to 03:00 EET on 25 October 2026, so 03:30 occurs twice.
    expect(formatDateTime('2026-10-25T00:30:00Z', sofia)).toBe('25.10.2026, 03:30')
    expect(formatDateTime('2026-10-25T01:30:00Z', sofia)).toBe('25.10.2026, 03:30')
    expect(formatDateTime('2026-10-25T02:30:00Z', sofia)).toBe('25.10.2026, 04:30')
  })

  it('describes an age as преди … мин, ч or дни', () => {
    const now = Date.parse('2026-11-30T12:00:00Z')
    expect(formatRelative('2026-11-30T11:55:00Z', now)).toBe('преди 5 мин')
    expect(formatRelative('2026-11-30T10:00:00Z', now)).toBe('преди 2 ч')
    expect(formatRelative('2026-11-27T12:00:00Z', now)).toBe('преди 3 дни')
    expect(formatRelative('2026-11-30T12:05:00Z', now)).toBe('преди 0 мин')
    expect(formatRelative(null, now)).toBeNull()
    expect(formatRelative('not a date', now)).toBeNull()
  })

  it('returns a dash for missing or invalid values', () => {
    expect(formatDateTime(null, sofia)).toBe('—')
    expect(formatTime('garbage', sofia)).toBe('—')
    expect(formatWhen(undefined, sofia)).toBe('—')
  })

  it('formats calendar dates and months and parses дд.мм.гггг fields', () => {
    expect(formatCalendarDate('2026-11-30')).toBe('30.11.2026')
    expect(formatCalendarMonth('2026-11')).toBe('11.2026')
    expect(parseDisplayDate('30.11.2026')).toBe('2026-11-30')
    expect(parseDisplayDate('1.2.2026')).toBe('2026-02-01')
    expect(parseDisplayDate('31.02.2026')).toBeNull()
    expect(parseDisplayDate('2026-11-30')).toBeNull()
    expect(parseDisplayDateTime('30.11.2026 13:35')).toBe('2026-11-30T13:35')
    expect(parseDisplayDateTime('30.11.2026 24:00')).toBeNull()
    expect(displayLocalValue('2026-11-30')).toBe('30.11.2026')
    expect(displayLocalValue('2026-11-30T08:05')).toBe('30.11.2026 08:05')
  })
})

describe('property-zone calendar days', () => {
  it('reads the day of a moment in the property zone, not the browser', () => {
    expect(localCalendarDay('2026-12-18T22:30:00Z', sofia)).toBe('2026-12-19')
    expect(localCalendarDay('2026-12-18T21:59:00Z', sofia)).toBe('2026-12-18')
    expect(localCalendarDay('not a date', sofia)).toBe('')
  })

  it('turns a local wall time into its instant, across both DST changes', () => {
    expect(zonedInstant('2026-12-18', '00:00', sofia)?.toISOString()).toBe('2026-12-17T22:00:00.000Z')
    expect(zonedInstant('2026-07-01', '23:59:59', sofia)?.toISOString()).toBe('2026-07-01T20:59:59.000Z')
    expect(zonedInstant('2026-03-29', '00:00', sofia)?.toISOString()).toBe('2026-03-28T22:00:00.000Z')
    expect(zonedInstant('2026-03-29', '03:30', sofia)?.toISOString()).toBe('2026-03-29T01:30:00.000Z')
    expect(zonedInstant('2026-10-25', '03:30', sofia)?.toISOString()).toBe('2026-10-25T00:30:00.000Z')
    expect(zonedInstant('2026-13-01', '00:00', sofia)).toBeNull()
  })
})
