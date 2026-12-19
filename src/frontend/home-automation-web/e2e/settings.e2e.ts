import { expect, root, test } from './support/test'

const order = ['Имот', 'Стаи', 'Автоматизации', 'Отчет', 'Доставчици']

test('Settings has one section per topic with an icon, and a menu of the sections', async ({ page, api }) => {
  await page.goto(`${root}/settings`)
  await expect(page.getByRole('heading', { name: 'Settings', level: 1 })).toBeVisible()
  await expect(page.getByRole('heading', { level: 2 })).toHaveText(order)
  for (const title of order) await expect(page.getByRole('heading', { name: title, level: 2 }).locator('svg')).toHaveCount(1)
  const menu = page.getByRole('navigation', { name: 'Settings sections' })
  await expect(menu.getByRole('link')).toHaveText(order)
  await expect(menu.getByRole('link', { name: 'Отчет' })).toHaveAttribute('href', '#report')

  const rooms = page.getByRole('region', { name: 'Стаи' })
  await expect(rooms.getByRole('heading', { level: 4 })).toHaveText(['Кухня', 'Стая 1', 'Мазе'])
  await expect(rooms).toContainText('1 device')
  await expect(page.getByRole('region', { name: 'Имот' })).toContainText(/Devices\s*21/)
  await expect(page.getByRole('region', { name: 'Доставчици' }).getByRole('heading', { name: 'Daikin локално (LAN)' })).toBeVisible()
  expect(api.writes()).toEqual([])
})

test('the report settings live in Settings and save the tariff and summary times', async ({ page, api }) => {
  api.put('/properties/1/energy-report/settings', { status: 204 })
  await page.goto(`${root}/settings#report`)
  const report = page.getByRole('region', { name: 'Отчет' })
  const form = report.getByRole('region', { name: 'Настройки на отчета' })
  await expect(form).toBeVisible()
  await form.getByRole('textbox', { name: 'Цена на kWh от мрежата (€)' }).fill('0,30')
  await form.getByRole('textbox', { name: 'Час (чч:мм)' }).first().fill('07:30')
  await form.getByRole('button', { name: 'Запази настройките' }).click()
  await expect(form.getByRole('status')).toHaveText('Настройките са запазени.')
  const [save] = api.writes('/properties/1/energy-report/settings')
  expect(save.method).toBe('PUT')
  expect(save.body).toMatchObject({ gridPricePerKwh: 0.3, dailyTime: '07:30', dailyEnabled: true })
  expect(save.headers['x-csrf-token']).toBeTruthy()
})

test('the report page links to its settings instead of repeating the form', async ({ page }) => {
  await page.goto(`${root}/report`)
  await expect(page.getByRole('heading', { name: 'Отчет', level: 1 })).toBeVisible()
  await expect(page.getByRole('region', { name: 'Настройки на отчета' })).toHaveCount(0)
  await page.getByRole('link', { name: /Настройки на отчета/ }).click()
  await expect(page).toHaveURL(/\/properties\/1\/settings#report$/)
  await expect(page.getByRole('region', { name: 'Настройки на отчета' })).toBeVisible()
})

test('on a phone Settings has no horizontal scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto(`${root}/settings`)
  await expect(page.getByRole('heading', { name: 'Доставчици', level: 2 })).toBeVisible()
  expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(390)
})
