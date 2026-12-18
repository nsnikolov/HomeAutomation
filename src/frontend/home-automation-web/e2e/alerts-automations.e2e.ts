import { incidents } from './support/fixtures'
import { expect, root, test } from './support/test'

test('Alerts lists the active incident and opens its timeline', async ({ page, api }) => {
  api.get('/properties/1/incidents/41', { incident: incidents.incidents[0], timeline: [], canAcknowledge: true })
  await page.goto(`${root}/alerts`)
  const row = page.getByRole('button', { name: /Батерията е под 30 %/ })
  await expect(row).toContainText('Active')
  await expect(row).toContainText('18.12.2026, 11:15')
  await row.click()
  await expect(page.getByRole('heading', { name: 'Батерията е под 30 %', level: 2 })).toBeVisible()
  expect(api.writes()).toEqual([])
})

test('Automations shows the simulate-only status and the run history', async ({ page, api }) => {
  await page.goto(`${root}/automations`)
  await expect(page.getByRole('heading', { name: 'Аларми и автоматизации', level: 1 })).toBeVisible()
  await expect(page.getByText('Автоматизации: само симулация')).toHaveAttribute('data-tone', 'warn')
  await expect(page.getByRole('switch', { name: 'Излишък от солар → бойлер включена' })).toHaveAttribute('aria-checked', 'false')
  const history = page.getByRole('region', { name: 'История на изпълненията' })
  await expect(history.getByRole('row')).toHaveCount(4)
  await expect(history).toContainText('18.12.2026, 11:30')
  await expect(history).toContainText('Щеше да се изпълни')
  await expect(history).toContainText('Пауза между изпълненията')
  expect(api.writes()).toEqual([])
})
