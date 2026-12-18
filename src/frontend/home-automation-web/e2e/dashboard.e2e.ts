import type { Page } from '@playwright/test'
import type { DashboardGroup, DashboardSnapshot } from '../src/shared/types'
import { dashboard } from './support/fixtures'
import type { MockApi } from './support/mock-api'
import { expect, root, test } from './support/test'

/** The dashboard as a server would keep it: GET returns the last saved layout, PUT saves under a new revision or fails. */
function savedLayout(api: MockApi, fail?: { status: number }) {
  const state: { layout: DashboardSnapshot; saves: number } = { layout: dashboard(), saves: 0 }
  api.get(`/properties/1/dashboard`, () => state.layout)
  api.put(`/properties/1/dashboard`, request => {
    if (fail) return { status: fail.status, json: { title: 'Conflict' } }
    const body = request.body as { revision: string; groups: DashboardGroup[] }
    state.saves += 1
    state.layout = { ...state.layout, revision: `r${state.saves + 1}`, groups: body.groups }
    return { status: 204 }
  })
  return state
}

const order = (groups: DashboardGroup[]) => groups.map(group => `${group.id}[${group.widgets.map(widget =>
  `${widget.id}:${widget.values.map(value => value.id).join(',')}`).join(' ')}]`).join(' ')
const tileOrder = (page: Page) => page.locator('[data-arrange-tile]').evaluateAll(cells => cells.map(cell => cell.getAttribute('data-arrange-tile')))
const settled = (page: Page) => expect(page.getByRole('button', { name: 'Премести Кухня' })).not.toHaveAttribute('aria-disabled')

test('shows the groups and their tiles with live values', async ({ page, api }) => {
  await page.goto(root)
  await expect(page.getByRole('heading', { name: 'Dashboard', level: 1 })).toBeVisible()
  await expect(page.getByText('Енергия', { exact: true })).toBeVisible()
  await expect(page.getByText('Климат', { exact: true })).toBeVisible()
  await expect(page.locator('.dash-tile')).toHaveCount(8)
  const master = page.locator('.dash-tile', { hasText: 'PV master' })
  await expect(master).toContainText('1240 W')
  await expect(master).toHaveAttribute('href', '/properties/1/growatt')
  await expect(page.locator('.dash-tile', { hasText: 'Бойлер' })).toHaveAttribute('data-state', 'off')
  expect(api.writes()).toEqual([])
})

test('mutes an offline device and an old reading with their chips', async ({ page }) => {
  await page.goto(root)
  const offline = page.locator('.dash-tile', { hasText: 'Стая 1' })
  await expect(offline).toHaveAttribute('data-offline', 'true')
  await expect(offline).toHaveAttribute('data-stale', 'true')
  await expect(offline).toContainText('Офлайн от 09:00')
  const old = page.locator('.dash-tile', { hasText: 'Мазе' })
  await expect(old).toHaveAttribute('data-stale', 'true')
  await expect(old).not.toHaveAttribute('data-offline')
  await expect(old).toContainText('преди 1 ч')
  await expect(page.locator('.dash-tile', { hasText: 'Кухня' })).not.toHaveAttribute('data-stale')
})

test('Arrange mode moves a tile, saves the whole order and Отмени puts it back', async ({ page, api }) => {
  const state = savedLayout(api)
  await page.goto(root)
  await expect(page.locator('.dash-tile')).toHaveCount(8)
  await expect(page.getByRole('button', { name: /^Премести/ })).toHaveCount(0)
  await page.getByRole('button', { name: 'Подреди' }).click()
  await expect(page.getByRole('button', { name: 'Готово' })).toBeVisible()
  await expect(page.locator('a.dash-tile')).toHaveCount(0)

  await page.getByRole('button', { name: 'Местене на PV master' }).click()
  await page.getByRole('menuitem', { name: '→ Напред' }).click()
  await expect.poll(() => tileOrder(page)).toEqual(['pv-slave', 'pv-master', 'battery', 'load', 'kitchen', 'room1', 'cellar', 'boiler'])
  await expect.poll(() => api.writes('/properties/1/dashboard').length).toBe(1)
  const [save] = api.writes('/properties/1/dashboard')
  expect(save.method).toBe('PUT')
  expect(save.headers['x-csrf-token']).toBe('e2e-antiforgery')
  expect((save.body as { revision: string }).revision).toBe('r1')
  expect(order((save.body as { groups: DashboardGroup[] }).groups))
    .toBe('energy[solar:pv-slave,pv-master,battery,load] climate[rooms:kitchen,room1,cellar,boiler]')
  await settled(page)

  await page.getByRole('button', { name: 'Отмени' }).click()
  await expect.poll(() => api.writes('/properties/1/dashboard').length).toBe(2)
  const undo = api.writes('/properties/1/dashboard')[1]
  expect((undo.body as { revision: string }).revision).toBe('r2')
  expect(order((undo.body as { groups: DashboardGroup[] }).groups))
    .toBe('energy[solar:pv-master,pv-slave,battery,load] climate[rooms:kitchen,room1,cellar,boiler]')
  await expect.poll(() => tileOrder(page)).toEqual(['pv-master', 'pv-slave', 'battery', 'load', 'kitchen', 'room1', 'cellar', 'boiler'])
  await settled(page)

  await page.getByRole('button', { name: 'Готово' }).click()
  await expect(page.getByRole('button', { name: 'Подреди' })).toBeVisible()
  await expect(page.locator('.dash-tile').first()).toContainText('PV master')
  expect(state.saves).toBe(2)
})

test('Arrange mode drags a tile into another group with the mouse', async ({ page, api }) => {
  savedLayout(api)
  await page.goto(root)
  await page.getByRole('button', { name: 'Подреди' }).click()
  const grip = page.getByRole('button', { name: 'Премести Кухня' })
  const target = page.locator('[data-arrange-tile="pv-slave"]')
  const from = (await grip.boundingBox())!
  const to = (await target.boundingBox())!
  await page.mouse.move(from.x + from.width / 2, from.y + from.height / 2)
  await page.mouse.down()
  await page.mouse.move(to.x + 10, to.y + to.height / 2, { steps: 12 })
  await page.mouse.up()
  await expect.poll(() => api.writes('/properties/1/dashboard').length).toBe(1)
  const [save] = api.writes('/properties/1/dashboard')
  expect(order((save.body as { groups: DashboardGroup[] }).groups))
    .toBe('energy[solar:pv-master,kitchen,pv-slave,battery,load] climate[rooms:room1,cellar,boiler]')
  await expect.poll(() => tileOrder(page)).toEqual(['pv-master', 'kitchen', 'pv-slave', 'battery', 'load', 'room1', 'cellar', 'boiler'])
})

test('a refused save puts the tiles back in their order and says why', async ({ page, api }) => {
  test.info().annotations.push({ type: 'expected-console', description: '409' })
  savedLayout(api, { status: 409 })
  await page.goto(root)
  await page.getByRole('button', { name: 'Подреди' }).click()
  await page.getByRole('button', { name: 'Местене на PV master' }).click()
  await page.getByRole('menuitem', { name: '→ Напред' }).click()
  await expect(page.getByRole('alert')).toContainText('Някой друг е променил таблото')
  await expect.poll(() => tileOrder(page)).toEqual(['pv-master', 'pv-slave', 'battery', 'load', 'kitchen', 'room1', 'cellar', 'boiler'])
  await expect(page.getByRole('button', { name: 'Отмени' })).toBeDisabled()
  expect(api.writes('/properties/1/dashboard')).toHaveLength(1)
})
