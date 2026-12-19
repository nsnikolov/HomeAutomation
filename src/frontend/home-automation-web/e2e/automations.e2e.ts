import { expect, root, test } from './support/test'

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
