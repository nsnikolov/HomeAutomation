import { expect, root, test } from './support/test'

test('Ден shows the totals of a day and Седмица the week by days', async ({ page, api }) => {
  await page.goto(`${root}/report?date=2026-12-17`)
  await expect(page.getByRole('heading', { name: 'Отчет', level: 1 })).toBeVisible()
  await expect(page.getByRole('region', { name: 'Солар произведено' })).toContainText('7,4 kWh')
  await expect(page.getByRole('region', { name: 'Внос от мрежата', exact: true })).toContainText('~1,1 kWh')
  await expect(page.getByRole('region', { name: 'Спестено от солар' })).toContainText('2,08 €')
  expect(api.requests.some(item => item.path === '/properties/1/energy-report' && item.search.get('period') === 'day' &&
    item.search.get('date') === '2026-12-17')).toBe(true)

  await page.getByRole('button', { name: 'Седмица' }).click()
  await expect(page).toHaveURL(/period=week/)
  const chart = page.getByRole('region', { name: 'По дни' })
  await expect(chart).toBeVisible()
  await expect(page.getByRole('region', { name: 'Солар произведено' })).toContainText('26,0 kWh')
  expect(api.requests.some(item => item.path === '/properties/1/energy-report' && item.search.get('period') === 'week')).toBe(true)

  await page.getByRole('button', { name: 'Предишен период' }).click()
  await expect(page).toHaveURL(/date=2026-12-10/)
  expect(api.writes()).toEqual([])
})
