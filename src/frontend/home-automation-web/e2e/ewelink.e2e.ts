import { expect, root, test } from './support/test'

test.beforeEach(({ api }) => {
  api.post('/ewelink/1/devices/:device/relay', { id: 'relay-1', status: 'confirmed', open: false })
})

test('a device that needs confirmation asks first; Отказ and Esc send nothing', async ({ page, api }) => {
  await page.goto(`${root}/ewelink`)
  const power = page.getByRole('button', { name: 'Изключи Inverter In' })
  await expect(power).toHaveAttribute('aria-pressed', 'true')

  await power.click()
  let dialog = page.getByRole('dialog', { name: 'Изключи Inverter In?' })
  await expect(dialog).toContainText('Сега: включено · 512 W')
  await expect(dialog.getByRole('button', { name: 'Отказ' })).toBeFocused()
  await dialog.getByRole('button', { name: 'Отказ' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)

  await power.click()
  dialog = page.getByRole('dialog', { name: 'Изключи Inverter In?' })
  await expect(dialog).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(api.writes()).toEqual([])

  await power.click()
  await page.getByRole('dialog').getByRole('button', { name: 'Изключи' }).click()
  await expect.poll(() => api.writes().length).toBe(1)
  const [command] = api.writes()
  expect(command.path).toBe('/ewelink/1/devices/inverter-in/relay')
  expect(command.body).toEqual({ on: false, confirmed: true })
  expect(command.headers['x-csrf-token']).toBe('e2e-antiforgery')
})

test('the boiler switches without a dialog', async ({ page, api }) => {
  await page.goto(`${root}/ewelink`)
  await page.getByRole('button', { name: 'Включи Boiler' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect.poll(() => api.writes().length).toBe(1)
  expect(api.writes()[0]).toMatchObject({ path: '/ewelink/1/devices/boiler/relay', body: { on: true, confirmed: false } })
  await expect(page.getByText('Потвърдено')).toBeVisible()
})

test('the read-only thermostat has no relay button', async ({ page }) => {
  await page.goto(`${root}/ewelink`)
  await expect(page.getByRole('heading', { name: 'Thermostat' })).toBeVisible()
  await expect(page.getByRole('button', { name: /^(Включи|Изключи) Thermostat$/ })).toHaveCount(0)
})
