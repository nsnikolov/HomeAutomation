import { expect, root, test } from './support/test'

test('chart cards with legends, latest values and estimated kWh for the range', async ({ page, api }) => {
  await page.goto(`${root}/energy`)
  await expect(page.getByRole('heading', { name: 'Energy', level: 1 })).toBeVisible()
  const solar = page.locator('.trend-card', { has: page.getByRole('heading', { name: 'Solar and household power' }) })
  const legend = solar.getByRole('list', { name: 'Solar and household power: latest recorded' })
  await expect(legend.getByRole('listitem')).toHaveText([/PV production \(sum of inverters\)\s*2[,\s ]?\d{3} W/, /Inverter output \(sum of inverters\)\s*1[,\s ]?\d{3} W/])
  await expect(solar.getByRole('img', { name: 'Solar and household power, last hour' })).toBeVisible()
  const totals = solar.getByRole('list', { name: 'Energy, Solar and household power' }).getByRole('listitem')
  await expect(totals).toHaveCount(2)
  await expect(totals.first()).toContainText(/PV production \(sum of inverters\)≈ 2[.,]2\d kWh/)
  await expect(totals.first()).toContainText(/estimate from recorded power · (9\d|100)% covered/)

  const battery = page.locator('.trend-card', { has: page.getByRole('heading', { name: 'Battery power' }) })
  const batteryTotals = battery.getByRole('list', { name: 'Energy, Battery power' }).getByRole('listitem')
  await expect(batteryTotals).toHaveText([/Charged≈ 0[.,]\d\d kWh/, /Discharged≈ 0[.,]\d\d kWh/])
  expect(api.requests.some(item => item.path === '/properties/1/telemetry' && item.search.get('metric') === 'pvPower' &&
    item.search.get('endpointId') === '2')).toBe(true)
  expect(api.writes()).toEqual([])
})

test('a longer range asks for six hours and the report link opens Отчет', async ({ page, api }) => {
  await page.goto(`${root}/energy`)
  await page.getByRole('combobox', { name: 'History range' }).selectOption('6')
  await expect(page.getByRole('img', { name: 'Solar and household power, last 6 hours' })).toBeVisible()
  const six = api.requests.find(item => item.path === '/properties/1/telemetry' &&
    Date.parse(item.search.get('to')!) - Date.parse(item.search.get('from')!) === 6 * 3_600_000)
  expect(six).toBeDefined()
  await page.getByRole('link', { name: 'Отчет' }).first().click()
  await expect(page).toHaveURL(/\/properties\/1\/report/)
  await expect(page.getByRole('heading', { name: 'Отчет', level: 1 })).toBeVisible()
})

test('without readings there is no estimate', async ({ page, api }) => {
  api.get('/properties/1/telemetry', [])
  await page.goto(`${root}/energy`)
  await expect(page.getByText('No provider readings were recorded in this range.').first()).toBeVisible()
  await expect(page.getByText(/kWh/)).toHaveCount(0)
})
