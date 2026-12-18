import AxeBuilder from '@axe-core/playwright'
import { expect, root, test } from './support/test'

// axe-core on every main page against WCAG 2.1 A and AA. Serious and critical violations fail the test; moderate and minor ones
// are attached to the report (and listed in the overnight progress file) for later.
const pages = ['', '/growatt', '/daikin', '/ewelink', '/tuya', '/devices', '/energy', '/report', '/history', '/alerts', '/automations', '/settings']

for (const path of pages) {
  test(`no serious accessibility violations on ${path || '/ (Dashboard)'}`, async ({ page }, testInfo) => {
    await page.goto(root + path)
    await expect(page.locator('h1').first()).toBeVisible()
    await expect(page.getByRole('status').filter({ hasText: /^(Loading|Зареждане)/ })).toHaveCount(0)
    const result = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze()
    const describe = (items: typeof result.violations) => items.map(item =>
      `${item.impact} ${item.id}: ${item.help} (${item.nodes.length}) ${item.nodes.slice(0, 3).map(node => node.target.join(' ')).join(' | ')}`)
    const minor = result.violations.filter(item => item.impact !== 'serious' && item.impact !== 'critical')
    if (minor.length) await testInfo.attach('axe-minor-violations', { body: describe(minor).join('\n'), contentType: 'text/plain' })
    expect(describe(result.violations.filter(item => item.impact === 'serious' || item.impact === 'critical'))).toEqual([])
  })
}
