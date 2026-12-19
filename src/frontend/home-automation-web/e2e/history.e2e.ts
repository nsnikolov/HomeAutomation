import { expect, root, test } from './support/test'

test('one compact selector row, local dates without a UTC offset and a coverage legend', async ({ page, api }) => {
  await page.setViewportSize({ width: 1280, height: 900 })
  await page.goto(`${root}/history`)
  await expect(page.getByRole('heading', { name: 'History', level: 1 })).toBeVisible()
  await expect(page.getByText("in the property's local time")).toBeVisible()

  const selection = page.getByRole('group', { name: 'History selection' })
  await expect(selection.getByRole('combobox')).toHaveCount(4)
  await expect(selection.getByRole('combobox', { name: 'Logical device' })).toHaveValue('101')
  await expect(selection.getByRole('button', { name: 'Refresh history' })).toBeVisible()
  const box = await selection.boundingBox()
  expect(box!.height).toBeLessThan(80)

  await expect(page.getByRole('heading', { name: 'Growatt master · PV production' })).toBeVisible()
  await expect(page.getByText('Hourly · 17.12.2026, 12:00 – 18.12.2026, 12:00 · W')).toBeVisible()
  const coverage = page.getByRole('region', { name: 'Data coverage' })
  await expect(coverage).toContainText('21 of 24 hours with readings · 88% of the time covered')
  await expect(coverage.getByRole('list', { name: 'Data quality' }).getByRole('listitem')).toHaveText(['Complete: 21', 'No reading reported: 3'])
  await expect(coverage).toContainText('One cell per hour.')
  await expect(page.locator('main')).not.toContainText(/GMT|UTC/)

  const request = api.requests.find(item => item.path === '/properties/1/logical-devices/101/history')
  expect(request?.search.get('metric')).toBe('pvPower')
  expect(request?.search.get('resolution')).toBe('hour')
  expect(api.writes()).toEqual([])
})

test('choosing another device and range updates the address and asks for its history', async ({ page, api }) => {
  await page.goto(`${root}/history`)
  await page.getByRole('combobox', { name: 'Logical device' }).selectOption('104')
  await expect(page.getByRole('heading', { name: 'Бойлер · Active power' })).toBeVisible()
  await page.getByRole('combobox', { name: 'Time range' }).selectOption('7d')
  await expect(page).toHaveURL(/device=104/)
  await expect(page).toHaveURL(/range=7d/)
  await expect(page.getByRole('region', { name: 'Data coverage' })).toContainText(/\d+ of \d+ (hours|days) with readings/)
  const requests = api.requests.filter(item => item.path === '/properties/1/logical-devices/104/history')
  expect(requests.some(item => Date.parse(item.search.get('to')!) - Date.parse(item.search.get('from')!) >= 6 * 86_400_000)).toBe(true)
  expect(api.writes()).toEqual([])
})

test('a custom range uses local dd.mm.yyyy fields', async ({ page }) => {
  await page.goto(`${root}/history?range=custom`)
  const form = page.getByRole('form', { name: 'Custom range' })
  await expect(form).toBeVisible()
  await expect(form.getByLabel('From')).toHaveValue(/^\d\d\.\d\d\.\d{4} \d\d:\d\d$/)
  await expect(form).toContainText("the property's local time")
})

test('on a phone the selectors stack without horizontal scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 844 })
  await page.goto(`${root}/history`)
  await expect(page.getByRole('heading', { name: 'Growatt master · PV production' })).toBeVisible()
  const width = await page.evaluate(() => document.documentElement.scrollWidth)
  expect(width).toBeLessThanOrEqual(390)
  const device = await page.getByRole('combobox', { name: 'Logical device' }).boundingBox()
  expect(device!.width).toBeGreaterThan(300)
})
