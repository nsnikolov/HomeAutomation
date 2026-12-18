import type { DaikinOutcome } from '../src/shared/types'
import { now } from './support/fixtures'
import { expect, root, test } from './support/test'

const card = (page: import('@playwright/test').Page, name: string) => page.locator('.daikin-card', { has: page.getByRole('heading', { name }) })

test('shows the air conditioners and the heat pump', async ({ page, api }) => {
  await page.goto(`${root}/daikin`)
  await expect(page.getByRole('heading', { name: 'Daikin ONECTA', level: 1 })).toBeVisible()
  const kitchen = card(page, 'Sturgel Kitchen')
  await expect(kitchen).toContainText('21.5 °C')
  await expect(kitchen.getByRole('button', { name: 'Захранване' })).toHaveAttribute('aria-pressed', 'true')
  await expect(kitchen.getByRole('button', { name: 'Захранване' })).toBeEnabled()
  const heatPump = card(page, 'Heatpump')
  await expect(heatPump).toContainText('Само наблюдение')
  await expect(heatPump.getByRole('button', { name: 'Захранване' })).toHaveCount(0)
  expect(api.writes()).toEqual([])
})

test('an offline unit shows its last values muted and no working controls', async ({ page, api }) => {
  await page.goto(`${root}/daikin`)
  const room = card(page, 'Room 1')
  await expect(room).toContainText('Офлайн от 09:00')
  await expect(room.locator('.daikin-values')).toHaveAttribute('data-stale', 'true')
  await expect(room.getByRole('button', { name: 'Захранване' })).toBeDisabled()
  await expect(room.getByRole('button', { name: 'Увеличи целевата температура' })).toBeDisabled()
  await expect(room.getByRole('button', { name: /^Режим/ })).toBeDisabled()
  await expect(room.getByRole('button', { name: /^Вентилатор/ })).toBeDisabled()
  await room.getByRole('button', { name: 'Захранване' }).click({ force: true })
  expect(api.writes()).toEqual([])
})

test('the fan menu lists Авто, Тихо and 1–5 and sends only the chosen setting', async ({ page, api }) => {
  const accepted = (operation: string, value: string): DaikinOutcome =>
    ({ id: `c-${value}`, operation, value, status: 'awaitingConfirmation', updatedAt: new Date(now).toISOString() })
  api.post('/daikin/1/devices/:device/commands', request => {
    const body = request.body as { operation: string; value: string }
    return accepted(body.operation, body.value)
  })
  await page.goto(`${root}/daikin`)
  const kitchen = card(page, 'Sturgel Kitchen')
  await kitchen.getByRole('button', { name: 'Вентилатор: Тихо' }).click()
  const menu = page.getByRole('menu', { name: 'Вентилатор' })
  await expect(menu.getByRole('menuitemradio')).toHaveText(['Авто', 'Тихо', 'Фиксирана 1', 'Фиксирана 2', 'Фиксирана 3', 'Фиксирана 4', 'Фиксирана 5'])
  await expect(menu.getByRole('menuitemradio', { name: 'Тихо' })).toHaveAttribute('aria-checked', 'true')

  await menu.getByRole('menuitemradio', { name: 'Тихо' }).click()
  expect(api.writes()).toEqual([])

  await kitchen.getByRole('button', { name: 'Вентилатор: Тихо' }).click()
  await page.getByRole('menuitemradio', { name: 'Фиксирана 3' }).click()
  await expect.poll(() => api.writes().length).toBe(1)
  const [command] = api.writes()
  expect(command.method).toBe('POST')
  expect(command.path).toBe('/daikin/1/devices/kitchen/commands')
  expect(command.headers['x-csrf-token']).toBe('e2e-antiforgery')
  expect(command.body).toEqual({ operation: 'fan', value: '3', expectedMode: 'heating' })
  await expect(kitchen).toContainText('Чака потвърждение')
})

test('Авто from the fan menu is a fan-mode command', async ({ page, api }) => {
  api.post('/daikin/1/devices/:device/commands', request => ({
    id: 'c-auto', ...(request.body as object), status: 'awaitingConfirmation', updatedAt: new Date(now).toISOString(),
  }))
  await page.goto(`${root}/daikin`)
  await card(page, 'Sturgel Kitchen').getByRole('button', { name: 'Вентилатор: Тихо' }).click()
  await page.getByRole('menuitemradio', { name: 'Авто' }).click()
  await expect.poll(() => api.writes().length).toBe(1)
  expect(api.writes()[0].body).toEqual({ operation: 'fanMode', value: 'auto', expectedMode: 'heating' })
})
