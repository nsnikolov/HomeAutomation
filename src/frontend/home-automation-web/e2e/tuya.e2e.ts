import { expect, root, test } from './support/test'

test('shows the assigned sensors, a low battery and the unassigned device', async ({ page, api }) => {
  await page.goto(`${root}/tuya`)
  const bedroom = page.locator('.device-card', { has: page.getByRole('heading', { name: 'Bedroom sensor' }) })
  await expect(bedroom).toContainText('Температура: 20,8 °C')
  await expect(bedroom).toContainText('Влажност: 47%')
  const cellar = page.locator('.device-card', { has: page.getByRole('heading', { name: 'Cellar sensor' }) })
  await expect(cellar.locator('.tuya-battery')).toHaveAttribute('data-tone', 'warn')
  await expect(cellar.locator('.tuya-battery')).toHaveAttribute('title', 'Слаба батерия: 14%')
  await expect(bedroom.locator('.tuya-battery')).not.toHaveAttribute('data-tone')
  await expect(page.getByText('2 онлайн · 0 офлайн · 1 със слаба батерия')).toBeVisible()
  await expect(page.getByText('Smart IR')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Присвои тук' })).toBeVisible()
  expect(api.writes()).toEqual([])
})
