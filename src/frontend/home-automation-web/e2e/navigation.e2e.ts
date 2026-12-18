import { expect, root, test } from './support/test'

// Every link of the main navigation, in order, with the page heading it opens. The shared fixture fails the test on any console
// error or on a request the mocked API does not answer.
const pages = [
  ['Live Growatt', '/growatt', 'Live Growatt'],
  ['Daikin ONECTA', '/daikin', 'Daikin ONECTA'],
  ['eWeLink Cloud', '/ewelink', 'eWeLink Cloud'],
  ['Smart Life / Tuya', '/tuya', 'Smart Life / Tuya'],
  ['Devices', '/devices', 'Devices'],
  ['Energy', '/energy', 'Energy'],
  ['Отчет', '/report', 'Отчет'],
  ['History', '/history', 'History'],
  ['Alerts', '/alerts', 'Alerts'],
  ['Automations', '/automations', 'Аларми и автоматизации'],
  ['Settings', '/settings', 'Settings'],
  ['Dashboard', '', 'Dashboard'],
] as const

test('goes through every page of the navigation without console errors', async ({ page, api }) => {
  await page.goto(root)
  await expect(page.getByRole('heading', { name: 'Dashboard', level: 1 })).toBeVisible()
  const navigation = page.getByRole('navigation', { name: 'Main navigation' })
  for (const [link, path, heading] of pages) {
    await navigation.getByRole('link', { name: link, exact: true }).click()
    await expect(page).toHaveURL(new RegExp(`${root}${path}(\\?.*)?$`))
    await expect(page.getByRole('heading', { name: heading, level: 1 })).toBeVisible()
    await expect(navigation.getByRole('link', { name: link, exact: true })).toHaveAttribute('aria-current', 'page')
  }
  expect(api.writes()).toEqual([])
})

test('an unknown address inside the property returns to the dashboard', async ({ page }) => {
  await page.goto(`${root}/no-such-page`)
  await expect(page).toHaveURL(new RegExp(`${root}$`))
  await expect(page.getByRole('heading', { name: 'Dashboard', level: 1 })).toBeVisible()
})
