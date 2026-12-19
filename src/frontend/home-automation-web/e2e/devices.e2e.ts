import type { Page } from '@playwright/test'
import { expect, root, test } from './support/test'

const row = (page: Page, name: string) => page.locator('.logical-row', { has: page.getByRole('heading', { name, exact: true }) })

test('one filter bar, compact rows with type, provider, room, status and freshness', async ({ page, api }) => {
  await page.goto(`${root}/devices`)
  await expect(page.getByRole('heading', { name: 'Devices', level: 1 })).toBeVisible()
  const filters = page.getByRole('group', { name: 'Filter devices' })
  await expect(filters.getByRole('searchbox', { name: 'Search devices' })).toBeVisible()
  for (const name of ['Device type', 'Room', 'Provider', 'Kind', 'Assignment', 'Status']) await expect(filters.getByRole('combobox', { name })).toBeVisible()
  await expect(page.getByRole('group', { name: 'Filter logical devices' })).toHaveCount(0)
  // The filters wrap in at most two lines at desktop width.
  const tops = new Set(await filters.locator(':scope > *').evaluateAll(items => items.map(item => Math.round(item.getBoundingClientRect().top / 10))))
  expect(tops.size).toBeLessThanOrEqual(2)

  const kitchen = row(page, 'Кухня климатик')
  await expect(kitchen).toContainText('Air Conditioner · Кухня')
  await expect(kitchen).toContainText('Sturgel Kitchen · Daikin ONECTA')
  await expect(kitchen).toContainText('Online')
  await expect(kitchen).toContainText('преди 3 мин')
  await expect(kitchen.locator('.device-icon svg')).toHaveCount(1)
  await expect(row(page, 'Стая 1 климатик')).toContainText('Офлайн от 09:00')
  await expect(row(page, 'Мазе')).toContainText('Stale')
  await expect(row(page, 'Мазе')).toContainText('преди 1 ч')
  await expect(page.locator('.logical-row')).toHaveCount(5)
  expect(api.writes()).toEqual([])
})

test('the ⋯ menu holds the device actions; Edit details opens and cancels without a request', async ({ page, api }) => {
  await page.goto(`${root}/devices`)
  const boiler = row(page, 'Бойлер')
  await boiler.getByRole('button', { name: 'Actions for Бойлер' }).click()
  await expect(page.getByRole('menuitem')).toHaveText(['Replace device', 'Unassign', 'Edit details', 'Archive'])
  await page.getByRole('menuitem', { name: 'Edit details' }).click()
  const form = page.getByRole('form', { name: 'Edit Бойлер' })
  await expect(form.getByLabel('Name')).toHaveValue('Бойлер')
  await form.getByRole('button', { name: 'Cancel' }).click()
  await expect(form).toHaveCount(0)
  expect(api.writes()).toEqual([])
})

test('details open in the row, with the previous hardware', async ({ page }) => {
  await page.goto(`${root}/devices`)
  const boiler = row(page, 'Бойлер')
  await expect(boiler.getByText('Old boiler relay')).toBeHidden()
  await boiler.getByText('Details · Previous devices (1)').click()
  await expect(boiler.getByText(/Old boiler relay · eWeLink · from its first recorded reading until/)).toBeVisible()
  await expect(boiler.getByRole('list', { name: 'Boiler capabilities' })).toContainText('Active Power')
})

test('search and filters narrow the list', async ({ page }) => {
  await page.goto(`${root}/devices`)
  await page.getByRole('searchbox', { name: 'Search devices' }).fill('boiler')
  await expect(page.locator('.logical-row')).toHaveCount(1)
  await expect(row(page, 'Бойлер')).toBeVisible()
  await expect(page.locator('.device-row-name a', { hasText: 'Boiler' })).toHaveCount(1)
  await page.getByRole('searchbox', { name: 'Search devices' }).fill('')
  await page.getByRole('combobox', { name: 'Room' }).selectOption({ label: 'Мазе' })
  await expect(page.locator('.logical-row')).toHaveCount(1)
  await expect(row(page, 'Мазе')).toBeVisible()
  await page.getByRole('combobox', { name: 'Status' }).selectOption('archived')
  await page.getByRole('combobox', { name: 'Room' }).selectOption({ label: 'All rooms' })
  await expect(row(page, 'Стар сензор')).toContainText('Archived')
})

test('on a phone the filters form two columns under a full-width search', async ({ page }) => {
  await page.setViewportSize({ width: 390, height: 900 })
  await page.goto(`${root}/devices`)
  const filters = page.getByRole('group', { name: 'Filter devices' })
  const search = (await filters.locator('.search').boundingBox())!
  const room = (await filters.getByRole('combobox', { name: 'Room' }).boundingBox())!
  const kind = (await filters.getByRole('combobox', { name: 'Kind' }).boundingBox())!
  expect(search.width).toBeGreaterThan(300)
  expect(room.width).toBeLessThan(search.width / 2 + 10)
  expect(Math.abs(room.width - kind.width)).toBeLessThan(4)
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)
  expect(overflow).toBeLessThanOrEqual(0)
})
