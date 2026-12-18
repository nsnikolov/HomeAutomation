import { expect, root, test } from './support/test'

test('opens on the power flow with PV per inverter and today’s totals', async ({ page, api }) => {
  await page.goto(`${root}/growatt`)
  await expect(page.getByRole('heading', { name: 'Live Growatt', level: 1 })).toBeVisible()
  await expect(page.getByRole('button', { name: 'Поток' })).toHaveAttribute('aria-pressed', 'true')
  const flow = page.getByRole('region', { name: 'Поток на енергията' })
  await expect(flow).toContainText('Солар')
  await expect(flow).toContainText('2220 W')

  const master = page.getByRole('region', { name: 'Growatt master' })
  const slave = page.getByRole('region', { name: 'Growatt slave' })
  await expect(master).toContainText('Солар')
  await expect(master).toContainText('1240 W')
  await expect(slave).toContainText('980 W')
  await expect(page.getByRole('meter', { name: 'Натоварване на Growatt master' })).toHaveAttribute('aria-valuenow', '14')

  const today = page.getByRole('region', { name: 'Днес' })
  await expect(today.getByText('Произведено от солар', { exact: true }).locator('..')).toContainText('7,4 kWh')
  await expect(today).toContainText('Master 4,1 kWh + Slave 3,3 kWh')
  await expect(today.getByText('Консумация', { exact: true }).locator('..')).toContainText('6,5 kWh')
  await expect(today.getByText('Дял на солара', { exact: true }).locator('..')).toContainText('100 %')
  expect(api.writes()).toEqual([])
})

test('Детайли shows the summary view and keeps the choice in the address', async ({ page }) => {
  await page.goto(`${root}/growatt`)
  await page.getByRole('button', { name: 'Детайли' }).click()
  await expect(page).toHaveURL(/view=details/)
  await expect(page.getByRole('heading', { name: 'Growatt monitoring' })).toBeVisible()
  await expect(page.getByRole('region', { name: 'Поток на енергията' })).toHaveCount(0)
  await page.reload()
  await expect(page.getByRole('button', { name: 'Детайли' })).toHaveAttribute('aria-pressed', 'true')
  await page.getByRole('button', { name: 'Поток' }).click()
  await expect(page.getByRole('region', { name: 'Поток на енергията' })).toBeVisible()
})
