import type { Incident } from '../src/shared/alerts'
import { ago, incidents, property } from './support/fixtures'
import { expect, root, test } from './support/test'

const incident = (id: number, title: string, patch: Partial<Incident>): Incident => ({
  ...incidents.incidents[0], id, propertyName: property.name, title, correlationKey: `key-${id}`, ...patch,
})
// The page clock is 18.12.2026 12:00 in Sofia (10:00 UTC).
const list = [
  incident(51, 'Мрежата отпадна', { severity: 'critical', originalSeverity: 'critical', maxSeverity: 'critical', startedAt: ago(20) }),
  incident(52, 'Батерията е под 30 %', { startedAt: ago(45), acknowledgedAt: ago(30) }),
  incident(53, 'Слаб сигнал', { severity: 'info', originalSeverity: 'info', maxSeverity: 'warning', status: 'resolved',
    startedAt: ago(14 * 60), resolvedAt: ago(13 * 60) }),
  incident(54, 'Висока температура', { status: 'resolved', startedAt: ago(40 * 60), resolvedAt: ago(10 * 60) }),
]

test.beforeEach(({ api }) => {
  api.get('/properties/1/incidents', request => {
    const status = request.search.get('status')
    return { canAcknowledge: true, incidents: list.filter(item => !status || item.status === status) }
  })
})

test('active incidents are a list by day with severity icons, status and local times', async ({ page, api }) => {
  await page.goto(`${root}/alerts`)
  await expect(page.getByRole('heading', { name: 'Alerts', level: 1 })).toBeVisible()
  const today = page.getByRole('region', { name: 'Today · 18.12.2026' })
  await expect(today.getByRole('listitem')).toHaveCount(2)
  const critical = today.getByRole('button', { name: /Мрежата отпадна/ })
  await expect(critical).toContainText('Critical')
  await expect(critical).toContainText('11:40')
  await expect(critical.locator('.incident-status')).toHaveText('Active')
  await expect(critical.locator('.severity svg')).toHaveCount(1)
  await expect(today.getByRole('button', { name: /Батерията е под 30 %/ }).locator('.incident-status')).toHaveText('Acknowledged')
  await expect(page.getByRole('region', { name: /Yesterday/ })).toHaveCount(0)
  expect(api.requests.find(item => item.path === '/properties/1/incidents')?.search.get('status')).toBe('active')
  await expect(page.locator('main')).not.toContainText(/GMT|UTC/)
  expect(api.writes()).toEqual([])
})

test('all incidents are grouped under today, yesterday and older dates; a row opens its timeline', async ({ page, api }) => {
  api.get('/properties/1/incidents/53', { incident: list[2], timeline: [], canAcknowledge: true })
  await page.goto(`${root}/alerts`)
  await page.getByRole('combobox', { name: 'Status' }).selectOption('')
  await expect(page.locator('.incident-day-heading')).toHaveText(['Today · 18.12.2026', 'Yesterday · 17.12.2026', '16.12.2026'])
  const resolved = page.getByRole('button', { name: /Слаб сигнал/ })
  await expect(resolved).toContainText('22:00 – 23:00')
  await expect(resolved).toContainText('reached Warning')
  await expect(resolved.locator('.incident-status')).toHaveText('Resolved')
  // Resolved on another day: the end shows its date too.
  await expect(page.getByRole('button', { name: /Висока температура/ })).toContainText('20:00 – 18.12.2026, 02:00')
  await resolved.click()
  await expect(resolved).toHaveAttribute('aria-expanded', 'true')
  await expect(page.getByRole('heading', { name: 'Слаб сигнал', level: 2 })).toBeVisible()
  expect(api.writes()).toEqual([])
})

test('date filters are dd.mm.yyyy days in the property zone', async ({ page, api }) => {
  await page.goto(`${root}/alerts`)
  const from = page.getByRole('textbox', { name: 'From' })
  await expect(from).toHaveAttribute('placeholder', 'дд.мм.гггг')
  await from.fill('17.12.2026')
  await page.getByRole('textbox', { name: 'To' }).fill('18.12.2026')
  await expect.poll(() => api.requests.filter(item => item.path === '/properties/1/incidents').at(-1)?.search.get('to'))
    .toBe('2026-12-18T21:59:59.000Z')
  const last = api.requests.filter(item => item.path === '/properties/1/incidents').at(-1)!
  expect(last.search.get('from')).toBe('2026-12-16T22:00:00.000Z')
  await expect(from).toHaveValue('17.12.2026')
})

test('without incidents there is a clear empty state that can show all of them', async ({ page, api }) => {
  api.get('/properties/1/incidents', request => ({ canAcknowledge: true, incidents: request.search.get('status') ? [] : list.slice(2) }))
  await page.goto(`${root}/alerts`)
  await expect(page.getByRole('heading', { name: 'No active incidents' })).toBeVisible()
  await expect(page.getByText('Every enabled alert rule is within its limits.')).toBeVisible()
  await page.getByRole('button', { name: 'Show all incidents' }).click()
  await expect(page.getByRole('combobox', { name: 'Status' })).toHaveValue('')
  await expect(page.getByRole('button', { name: /Слаб сигнал/ })).toBeVisible()
  expect(api.requests.filter(item => item.path === '/properties/1/incidents').at(-1)?.search.has('status')).toBe(false)
})
