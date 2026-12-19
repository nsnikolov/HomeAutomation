import { expect, test as base } from '@playwright/test'
import * as data from './fixtures'
import { MockApi } from './mock-api'

/** Adds the defaults every page of the property needs; a test overrides any of them with its own handler. */
export function withDefaults(api: MockApi) {
  const id = data.property.id
  const preferences = { order: {}, hidden: [] }
  return api
    .get('/session', { email: data.email })
    .get('/session/csrf', { token: 'e2e-antiforgery' })
    .get('/properties', [data.property])
    .get('/notifications/summary', data.summary)
    .get('/notifications', { items: [], next: null })
    .get('/notifications/preferences', data.preferences)
    .get('/push/key', { available: false, publicKey: null, reason: 'unavailable' })
    .get('/push/subscriptions', [])
    .get(`/properties/${id}/dashboard`, () => data.dashboard())
    .get(`/properties/${id}/dashboard/sources`, data.dashboardSources)
    .get(new RegExp(`^/properties/${id}/device-preferences/\\w+$`), preferences)
    .get(`/properties/${id}/growatt`, data.growatt)
    .get(`/daikin/${id}`, data.daikin)
    .get(`/ewelink/${id}`, data.ewelink)
    .get(`/tuya/${id}`, data.tuya)
    .get(`/properties/${id}/state`, { devices: data.stateDevices, installation: [], alerts: [], solar: data.growatt.data!.solar })
    .get(`/properties/${id}/rooms`, data.rooms)
    .get(`/properties/${id}/telemetry`, request => data.telemetry(request.search))
    .get('/system/health', { database: 'ok', simulator: 'disabled', lastSuccess: data.ago(2), pollSeconds: 300 })
    .get('/property-management', data.propertyManagement)
    .get(`/properties/${id}/logical-devices`, data.logicalDevices)
    .get(`/properties/${id}/logical-devices/physical-devices`, data.physicalDevices)
    .get(new RegExp(`^/properties/${id}/logical-devices/(\\d+)/history$`), request =>
      data.logicalHistory(Number(request.path.split('/')[4]), request.search))
    .get(`/properties/${id}/transferable-devices`, [])
    .get(`/properties/${id}/room-management`, data.managedRooms)
    .get(new RegExp(`^/properties/${id}/energy-report$`), request =>
      request.search.get('period') === 'week' ? data.reportWeek() : data.reportDay(request.search.get('date') ?? '2026-12-17'))
    .get(`/properties/${id}/incidents`, request => request.search.get('status') === 'active' ? data.incidents
      : { canAcknowledge: true, incidents: data.incidents.incidents })
    .get(`/properties/${id}/alert-rules`, data.alertRules)
    .get(`/properties/${id}/alert-rules/catalog`, [])
    .get(`/properties/${id}/alert-rules/templates`, { templates: [], gridOutageSetup: null })
    .get(`/properties/${id}/automations`, () => data.automations())
    .get(`/properties/${id}/automations/runs`, data.automationRuns)
    .get(`/properties/${id}/automations/episodes`, data.automationEpisodes)
    .get(`/properties/${id}/automations/stats`, [])
    .get(`/properties/${id}/automations/templates`, [])
    .get(`/properties/${id}/automations/devices`, [])
    .get(`/configuration/properties/${id}`, { canEdit: true, keyAvailable: true, providers: [] })
    .get('/configuration/global', { canEdit: false, keyAvailable: true, providers: [] })
    .get(`/configuration/properties/${id}/daikin-local`, {
      canEdit: true, revision: 1, enabled: false, pollSeconds: 60, devices: [], candidates: [], source: 'profile',
      disabledByInstallation: true, minimumPollSeconds: 15, maximumPollSeconds: 900,
    })
}

type Fixtures = { api: MockApi; consoleErrors: string[] }

/**
 * Every test gets the mocked API with the defaults above, the clock fixed at `now` (timers still run) and a check that the page
 * logged no console error and asked for nothing the mock does not know.
 */
export const test = base.extend<Fixtures>({
  consoleErrors: async ({ page }, use) => {
    const errors: string[] = []
    page.on('console', message => { if (message.type() === 'error') errors.push(message.text()) })
    page.on('pageerror', error => errors.push(`Uncaught: ${error.message}`))
    await use(errors)
  },
  api: [async ({ page, consoleErrors }, use, testInfo) => {
    const api = withDefaults(new MockApi())
    await page.clock.setFixedTime(data.now)
    await api.install(page)
    await use(api)
    if (testInfo.status === testInfo.expectedStatus) {
      expect(api.unhandled, 'requests without a mocked answer').toEqual([])
      // Answers a test returned with an error status on purpose are logged by the browser as failed loads.
      const expected = new Set(testInfo.annotations.filter(item => item.type === 'expected-console').map(item => item.description))
      expect(consoleErrors.filter(text => ![...expected].some(part => part && text.includes(part))), 'console errors').toEqual([])
    }
  }, { auto: true }],
})

export { expect }
export const root = `/properties/${data.property.id}`
