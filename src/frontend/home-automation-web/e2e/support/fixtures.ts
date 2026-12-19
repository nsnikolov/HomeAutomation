// Mocked /api/v1 responses for the end-to-end tests, typed with the application's own response types so a changed contract
// fails the type check. Device names are the installation's; there are no secrets, addresses, accounts or other personal data.
import type { AlertRuleList, IncidentList, NotificationPreferences, NotificationSummary } from '../../src/shared/alerts'
import type { AutomationEpisode, AutomationOverview, AutomationRun } from '../../src/shared/automations'
import type { EnergyDay, EnergyReport } from '../../src/shared/energyReport'
import type {
  DaikinDevice, DaikinState, DashboardGroup, DashboardReading, DashboardSnapshot, DashboardSource, Device, EwelinkDevice, EwelinkState,
  GrowattState, HistoryBucket, InstallationValue, LogicalAssignment, LogicalDevice, LogicalDeviceList, LogicalHistory, PhysicalDeviceList, Point, Property, PropertyManagementView,
  Reading, TuyaDevice, TuyaReading, TuyaState,
} from '../../src/shared/types'

/** The clock of every test: Friday 18 December 2026, 12:00 in Sofia. */
export const now = Date.parse('2026-12-18T10:00:00Z')
export const ago = (minutes: number) => new Date(now - minutes * 60_000).toISOString()

export const property: Property = { id: 1, name: 'Countryside House', timeZone: 'Europe/Sofia' }
export const email = 'owner@example.test'

// Live Growatt: two parallel inverters and the shared battery.
const growattAt = ago(2)
const reading = (metric: Reading['metric'], unit: string | null, number: number | null, code: string | null = null): Reading =>
  ({ metric, unit, observedAt: growattAt, number, flag: null, code, quality: 'fresh' })
const inverter = (id: number, name: string, measurements: Reading[], patch: Partial<Device> = {}): Device => ({
  id, roomId: null, name, kind: 'inverter', manufacturer: 'Growatt', model: 'SPF 5000 ES', connectivity: 'online', faultCode: null,
  lastContactAt: growattAt, quality: 'fresh', availability: 'online', reportedConnectivity: 'online', latestReadingAt: growattAt, provider: 'growatt',
  endpoints: [{ id, name: 'Main', capabilities: measurements.map(item => ({ code: item.metric, access: 'readOnly' as const })), measurements }],
  ...patch,
})
const solar = (patch: Partial<InstallationValue>): InstallationValue => ({
  slot: 'pvPower', basis: 'inverters', state: 'available', number: 0, unit: 'W', text: null, observedAt: growattAt, used: 2, expected: 2,
  reason: null, ...patch,
})
export const growattDevices: Device[] = [
  inverter(1, 'Growatt master', [reading('pvVoltage', 'V', 310), reading('pvPower', 'W', 1240), reading('activePower', 'W', 610),
    reading('acInputPower', 'W', 0), reading('batteryPower', 'W', 420), reading('inverterLoadPercent', '%', 14), reading('gridVoltage', 'V', 231),
    reading('gridFrequency', 'Hz', 50), reading('operatingMode', null, null, 'Battery'), reading('pvEnergyToday', 'kWh', 4.1),
    reading('outputEnergyToday', 'kWh', 3.6), reading('batteryDischargedEnergyToday', 'kWh', 1.2)],
  { pvInputs: [{ endpointId: 1, state: 'generating', reason: 'aboveThreshold', rawWatts: 1240, displayWatts: 1240 }] }),
  inverter(2, 'Growatt slave', [reading('pvVoltage', 'V', 305), reading('pvPower', 'W', 980), reading('activePower', 'W', 450),
    reading('acInputPower', 'W', 0), reading('batteryPower', 'W', 310), reading('inverterLoadPercent', '%', 11), reading('pvEnergyToday', 'kWh', 3.3),
    reading('outputEnergyToday', 'kWh', 2.9), reading('batteryDischargedEnergyToday', 'kWh', 0.8)],
  { pvInputs: [{ endpointId: 2, state: 'generating', reason: 'aboveThreshold', rawWatts: 980, displayWatts: 980 }] }),
  { ...inverter(9, 'Growatt shared battery', [reading('batterySoc', '%', 86), reading('voltage', 'V', 53.1)]), kind: 'battery' },
]
export const growatt: GrowattState = {
  status: 'running', lastSuccess: growattAt,
  data: {
    installation: [], alerts: [], devices: growattDevices, solar: [
      solar({ slot: 'pvPower', number: 2220 }), solar({ slot: 'consumption', number: 1060 }),
      solar({ slot: 'gridSupply', number: 231, unit: 'V', text: 'present' }), solar({ slot: 'acInput', number: 0 }),
    ],
  },
}

// Daikin ONECTA: two air conditioners (one offline) and the read-only heat pump.
const daikinAt = ago(6)
export const daikinAc = (patch: Partial<DaikinDevice> = {}): DaikinDevice => ({
  id: 'kitchen', name: 'Sturgel Kitchen', model: 'dx23', roomId: null, connectivity: 'online', quality: 'fresh',
  observedAt: daikinAt, sourceAt: daikinAt, readingSource: 'cloud', readingAt: daikinAt, power: 'on', mode: 'heating',
  indoor: 21.5, target: 22, outdoor: 3, humidity: null, fan: null, fanMode: 'quiet', fault: null, command: null, openCommands: [],
  equipment: 'airConditioner', water: null,
  controls: {
    power: ['on', 'off'], modes: ['heating', 'cooling', 'auto', 'dry', 'fanOnly'], temperature: { min: 10, max: 30, step: 0.5 },
    fan: { min: 1, max: 5, step: 1 }, fanModes: ['auto', 'quiet', 'fixed'],
  },
  ...patch,
})
export const daikin: DaikinState = {
  status: 'connected', lastSuccess: daikinAt, manage: true, writes: true, unassigned: [],
  devices: [
    daikinAc(),
    daikinAc({ id: 'room1', name: 'Room 1', model: 'dx4', connectivity: 'offline', quality: 'stale', offlineSince: ago(180), power: 'off',
      indoor: 17, target: 20, fanMode: 'auto', observedAt: ago(180), sourceAt: ago(180), readingAt: ago(180) }),
    daikinAc({
      id: 'altherma', name: 'Heatpump', model: 'Altherma', equipment: 'heatPump', mode: 'heating', indoor: null, target: null, fanMode: null,
      controls: { power: [], modes: [], temperature: null, fan: null },
      water: {
        leaving: 38, target: 40, targetRange: null, controlMode: 'weatherDependent', setpointMode: 'weatherDependent', warning: false,
        emergency: false, providerUnit: '°C', targetAdvertisedWritable: false,
      },
    }),
  ],
}

// eWeLink: a protected inverter relay, the boiler (no confirmation) and a read-only thermostat.
const ewelinkAt = ago(1)
const ewelinkReading = (metric: Reading['metric'], unit: string | null, number: number): Reading =>
  ({ metric, unit, observedAt: ewelinkAt, number, flag: null, code: null, quality: 'fresh' })
export const relay = (patch: Partial<EwelinkDevice> = {}): EwelinkDevice => ({
  id: 'inverter-in', name: 'Inverter In', model: 'PSF-X67', roomId: null, connectivity: 'online', seenAt: ewelinkAt, quality: 'fresh',
  hasRelay: true, relay: true, relayAt: ewelinkAt, relayQuality: 'fresh', relayCapable: true, canWriteRelay: true, relayControlStatus: 'enabled',
  requiresRelayConfirmation: true, deviceId: 21, icon: 'inverterIn',
  measurements: [ewelinkReading('activePower', 'W', 512), ewelinkReading('voltage', 'V', 231), ewelinkReading('current', 'A', 2.3)],
  ...patch,
})
export const ewelink: EwelinkState = {
  status: 'connected', manage: true, lastSuccess: ewelinkAt, nextSync: new Date(now + 4 * 60_000).toISOString(), unassigned: [],
  canConfigureConfirmation: true, canViewLiveElectrical: false,
  devices: [
    relay(),
    relay({ id: 'boiler', name: 'Boiler', icon: 'boiler', deviceId: 22, relay: false, requiresRelayConfirmation: false,
      measurements: [ewelinkReading('activePower', 'W', 0), ewelinkReading('voltage', 'V', 230)] }),
    relay({ id: 'thermostat', name: 'Thermostat', model: 'THR320D', deviceId: 23, icon: 'thermostat', relay: null, hasRelay: false,
      relayCapable: false, canWriteRelay: false, relayControlStatus: 'unsupported', requiresRelayConfirmation: true,
      measurements: [ewelinkReading('temperature', '°C', 19.4), ewelinkReading('humidity', '%', 52)] }),
  ],
}

// Smart Life / Tuya: two temperature and humidity sensors and one unassigned device.
const tuyaAt = ago(12)
const tuyaReading = (code: string, metric: TuyaReading['metric'], unit: string | null, number: number): TuyaReading =>
  ({ code, metric, unit, number, flag: null, reportedAt: tuyaAt, quality: 'fresh' })
const sensor = (id: string, name: string, temperature: number, humidity: number, battery: number): TuyaDevice => ({
  id, name, model: 'Temperature Humidity Sensor', roomId: null, connectivity: 'online', receivedAt: tuyaAt, quality: 'fresh',
  specificationsAvailable: true,
  readings: [tuyaReading('va_temperature', 'temperature', '°C', temperature), tuyaReading('va_humidity', 'humidity', '%', humidity),
    tuyaReading('battery_percentage', 'batterySoc', '%', battery)],
})
export const tuya: TuyaState = {
  status: 'connected', manage: true, lastSuccess: tuyaAt, nextSync: new Date(now + 18 * 60_000).toISOString(), providerCode: null,
  devices: [sensor('t-bedroom', 'Bedroom sensor', 20.8, 47, 88), sensor('t-cellar', 'Cellar sensor', 9.6, 71, 14)],
  unassigned: [{ ...sensor('t-ir', 'Smart IR', 0, 0, 0), model: 'IR remote', readings: [], specificationsAvailable: false }],
}

// Dashboard: two groups; the Daikin tile of the offline unit and an old Tuya reading are muted.
const dashboardReading = (number: number | null, minutes: number, flag: boolean | null = null): DashboardReading =>
  ({ number, flag, code: null, observedAt: ago(minutes), provenance: 'provider' })
const source = (key: string, patch: Partial<DashboardSource>): DashboardSource => ({
  key, provider: 'growatt', deviceId: '1', deviceName: 'Growatt master', channel: null, metric: 'pvPower', unit: 'W',
  route: '/properties/1/growatt', reading: dashboardReading(0, 2), ...patch,
})
export const dashboardSources: DashboardSource[] = [
  source('growatt:1:PvPower', { reading: dashboardReading(1240, 2) }),
  source('growatt:2:PvPower', { deviceId: '2', deviceName: 'Growatt slave', reading: dashboardReading(980, 2) }),
  source('growatt:9:BatterySoc', { deviceId: '9', deviceName: 'Growatt shared battery', metric: 'batterySoc', unit: '%', reading: dashboardReading(86, 2) }),
  source('growatt:1:ActivePower', { metric: 'activePower', reading: dashboardReading(610, 2) }),
  source('daikin:kitchen:Temperature', { provider: 'daikin', deviceId: 'kitchen', deviceName: 'Sturgel Kitchen', metric: 'temperature', unit: '°C',
    route: '/properties/1/daikin', reading: dashboardReading(21.5, 6) }),
  source('daikin:room1:Temperature', { provider: 'daikin', deviceId: 'room1', deviceName: 'Room 1', metric: 'temperature', unit: '°C',
    route: '/properties/1/daikin', reading: dashboardReading(17, 180), availability: 'Offline', offlineSince: ago(180) }),
  source('tuya:t-cellar:Temperature', { provider: 'tuya', deviceId: 't-cellar', deviceName: 'Cellar sensor', metric: 'temperature', unit: '°C',
    route: '/properties/1/tuya', reading: dashboardReading(9.6, 95) }),
  source('ewelink:boiler:SwitchOn', { provider: 'ewelink', deviceId: 'boiler', deviceName: 'Boiler', metric: 'switchOn', unit: null,
    route: '/properties/1/ewelink', reading: dashboardReading(null, 1, false) }),
]
export const dashboardGroups = (): DashboardGroup[] => [
  {
    id: 'energy', title: 'Енергия', hidden: false, collapsed: false, widgets: [{
      id: 'solar', title: 'Солар', mode: 'compact', navigationSource: 'growatt:1:PvPower', values: [
        { id: 'pv-master', sourceKey: 'growatt:1:PvPower', label: 'PV master' },
        { id: 'pv-slave', sourceKey: 'growatt:2:PvPower', label: 'PV slave' },
        { id: 'battery', sourceKey: 'growatt:9:BatterySoc', label: 'Батерия' },
        { id: 'load', sourceKey: 'growatt:1:ActivePower', label: 'Товар' },
      ],
    }],
  },
  {
    id: 'climate', title: 'Климат', hidden: false, collapsed: false, widgets: [{
      id: 'rooms', title: 'Стаи', mode: 'compact', navigationSource: null, values: [
        { id: 'kitchen', sourceKey: 'daikin:kitchen:Temperature', label: 'Кухня' },
        { id: 'room1', sourceKey: 'daikin:room1:Temperature', label: 'Стая 1' },
        { id: 'cellar', sourceKey: 'tuya:t-cellar:Temperature', label: 'Мазе' },
        { id: 'boiler', sourceKey: 'ewelink:boiler:SwitchOn', label: 'Бойлер', variant: 'status' },
      ],
    }],
  },
]
export const dashboard = (patch: Partial<DashboardSnapshot> = {}): DashboardSnapshot =>
  ({ revision: 'r1', canEdit: true, groups: dashboardGroups(), sources: dashboardSources, ...patch })

// Energy report: one closed day, and the week up to it.
const day = (date: string, solarKwh: number, patch: Partial<EnergyDay> = {}): EnergyDay => ({
  date, start: `${date}T00:00:00+02:00`, end: `${date}T23:59:59+02:00`, closed: true,
  solar: { kwh: solarKwh, source: 'measured', partial: false }, consumption: { kwh: 9.4, source: 'measured', partial: false },
  gridImport: { kwh: 1.1, source: 'estimated', coverage: 0.97, partial: false }, batteryCharged: { kwh: 3.8, source: 'estimated', coverage: 1, partial: false },
  batteryDischarged: { kwh: 2.9, source: 'measured', partial: false },
  devices: [{ deviceId: 22, name: 'Boiler', provider: 'ewelink', energy: { kwh: 2.4, source: 'estimated', coverage: 0.8, partial: false } }],
  solarShare: Math.min(1, solarKwh / 9.4), gridIndependence: 0.88, surplusHours: null, surplusKwh: null, surplusSimulated: false,
  computedAt: ago(600), ...patch,
})
const settings = { gridPricePerKwh: 0.25, dailyEnabled: true, dailyTime: '08:00', weeklyEnabled: true, weeklyDay: 1, weeklyTime: '08:00' }
export const reportDay = (date: string): EnergyReport => ({
  period: 'day', from: date, to: date, days: [day(date, 7.4)], totals: day(date, 7.4),
  cost: { pricePerKwh: 0.25, currency: 'EUR', importCost: 0.28, solarSavings: 2.08 }, canEdit: true, settings, timeZone: 'Europe/Sofia',
})
export const reportWeek = (): EnergyReport => {
  const days = ['2026-12-14', '2026-12-15', '2026-12-16', '2026-12-17'].map((date, index) => day(date, 5 + index))
  return {
    period: 'week', from: '2026-12-14', to: '2026-12-20', days, totals: day('2026-12-14', 26, { consumption: { kwh: 37.6, source: 'measured', partial: true } }),
    cost: { pricePerKwh: 0.25, currency: 'EUR', importCost: 1.1, solarSavings: 8.3 }, canEdit: true, settings, timeZone: 'Europe/Sofia',
  }
}

// Alerts and automations.
export const summary: NotificationSummary = { unread: 0, unreadCritical: 0, unreadWarning: 0, activeCritical: [] }
export const incidents: IncidentList = {
  canAcknowledge: true, incidents: [{
    id: 41, propertyId: 1, propertyName: property.name, title: 'Батерията е под 30 %', correlationKey: 'battery-low', status: 'active',
    severity: 'warning', originalSeverity: 'warning', maxSeverity: 'warning', startedAt: ago(45), lastChangedAt: ago(45), resolvedAt: null,
    resolution: null, acknowledgedAt: null, rules: [],
  }],
}
export const preferences: NotificationPreferences = {
  info: { inApp: true, browser: false }, warning: { inApp: true, browser: true }, critical: { inApp: true, browser: true },
  events: { activated: true, escalated: true, deescalated: true, resolved: true, reminder: true },
}
export const alertRules: AlertRuleList = { canManage: true, rules: [] }
const run = (id: number, minutes: number, patch: Partial<AutomationRun> = {}): AutomationRun => ({
  id, ruleId: 7, ruleName: 'Излишък от солар → бойлер', fireId: `f${id}`, occurredAt: ago(minutes), triggerKind: 'condition',
  trigger: { summary: 'Батерия ≥ 95 % за 10 мин' }, actionIndex: 0, deviceId: 22, deviceName: 'Boiler', operation: 'power', value: 'on',
  mode: 'simulate', result: 'wouldRun', reason: null, reasonDetail: null, resolvedAt: null, ...patch,
})
export const automationRuns: AutomationRun[] = [run(3, 30), run(2, 90, { result: 'skipped', reason: 'cooldown' }), run(1, 1500)]
export const automationEpisodes: AutomationEpisode[] = []
export const automations = (): AutomationOverview => ({
  canManage: true, isOwner: true, incidentFamilies: [], episodes: [],
  settings: { live: false, stopped: false, stoppedAt: null, manualHoldMinutes: 60 },
  rules: [{
    id: 7, propertyId: 1, name: 'Излишък от солар → бойлер', enabled: false, mode: 'simulate', effectiveMode: 'simulate', revision: 1,
    createdAt: ago(10_000), updatedAt: ago(10_000), warnings: [], cooldownMinutes: 30, maxRunsPerHour: 2, priority: 10,
    trigger: { kind: 'schedule', schedule: { time: '11:00', days: ['monday', 'tuesday', 'wednesday', 'thursday', 'friday'] } },
    actions: [{ deviceId: 22, operation: 'power', value: 'on' }],
    status: { phase: 'inactive', result: 'false', lastEvaluatedAt: ago(1), lastFiredAt: null },
  }],
})

// Devices: the provider devices of the property (state), its rooms and its logical devices.
const providerDevice = (id: number, name: string, provider: string, kind: string, model: string, metric: Reading['metric'], unit: string | null,
  number: number | null, patch: Partial<Device> = {}): Device => ({
  id, roomId: null, name, kind, manufacturer: provider, model, connectivity: 'online', faultCode: null, lastContactAt: ago(3), quality: 'fresh',
  provider, availability: 'online', availabilityBasis: 'recentReading', latestReadingAt: ago(3), availabilityWindowSeconds: 900,
  endpoints: [{ id, name: 'Main', capabilities: [{ code: `${metric}Measurement`, access: 'readOnly' }],
    measurements: [{ metric, unit, observedAt: ago(3), number, flag: null, code: null, quality: 'fresh' }] }],
  ...patch,
})
export const rooms = [{ id: 1, name: 'Кухня' }, { id: 2, name: 'Стая 1' }, { id: 3, name: 'Мазе' }]
// Settings → Стаи: each room holds one logical device (Кухня климатик, Стая 1 климатик, Мазе).
export const managedRooms = rooms.map(room => ({ ...room, description: null, devices: 1 }))
export const stateDevices: Device[] = [
  ...growattDevices,
  providerDevice(11, 'Sturgel Kitchen', 'daikin', 'airConditioner', 'dx23', 'temperature', '°C', 21.5, { roomId: 1 }),
  providerDevice(12, 'Room 1', 'daikin', 'airConditioner', 'dx4', 'temperature', '°C', 17, {
    roomId: 2, connectivity: 'offline', availability: 'offline', availabilityBasis: 'providerOffline', quality: 'stale', lastContactAt: ago(180),
  }),
  providerDevice(13, 'Heatpump', 'daikin', 'heatPump', 'Altherma', 'leavingWaterTemperature', '°C', 38),
  providerDevice(21, 'Inverter In', 'ewelink', 'smartSwitch', 'PSF-X67', 'activePower', 'W', 512),
  providerDevice(22, 'Boiler', 'ewelink', 'smartSwitch', 'PSF-X67', 'activePower', 'W', 0),
  providerDevice(32, 'Cellar sensor', 'tuya', 'sensor', 'Temperature Humidity Sensor', 'temperature', '°C', 9.6, {
    roomId: 3, availability: 'stale', availabilityBasis: 'noRecentEvidence', quality: 'stale', lastContactAt: ago(95),
  }),
]
const assignment = (id: number, deviceId: number, deviceName: string, provider: string, model: string, capabilities: string[]): LogicalAssignment => ({
  id, channelKey: 'main', deviceId, deviceName, provider, manufacturer: provider, model, endpointId: null, endpointName: null,
  validFrom: '1970-01-01T00:00:00Z', validTo: null, assignedBy: 'initialization', assignedAt: ago(20_000), reason: null, capabilities,
})
const logical = (id: number, name: string, kind: string, roomId: number | null, current: LogicalAssignment[], patch: Partial<LogicalDevice> = {}): LogicalDevice => ({
  id, name, kind, roomId, description: null, createdAt: ago(20_000), updatedAt: ago(20_000), archivedAt: null, current, previous: [],
  creation: 'initialized', metrics: current.length ? [{ channelKey: 'main', metric: 'temperature', unit: '°C', aggregation: 'gauge', current: true }] : [],
  ...patch,
})
export const logicalDevices: LogicalDeviceList = {
  canManage: true,
  devices: [
    logical(101, 'Growatt master', 'Inverter', null, [assignment(1001, 1, 'Growatt master', 'growatt', 'SPF 5000 ES', ['PvPowerMeasurement'])],
      { metrics: [{ channelKey: 'main', metric: 'pvPower', unit: 'W', aggregation: 'gauge', current: true }] }),
    logical(102, 'Кухня климатик', 'AirConditioner', 1, [assignment(1002, 11, 'Sturgel Kitchen', 'daikin', 'dx23', ['TemperatureMeasurement'])]),
    logical(103, 'Стая 1 климатик', 'AirConditioner', 2, [assignment(1003, 12, 'Room 1', 'daikin', 'dx4', ['TemperatureMeasurement'])]),
    logical(104, 'Бойлер', 'SmartSwitch', null, [assignment(1004, 22, 'Boiler', 'ewelink', 'PSF-X67', ['ActivePowerMeasurement'])], {
      metrics: [{ channelKey: 'main', metric: 'activePower', unit: 'W', aggregation: 'gauge', current: true }],
      previous: [{ ...assignment(1000, 24, 'Old boiler relay', 'ewelink', 'POWR3', ['ActivePowerMeasurement']), validTo: ago(30_000) }],
    }),
    logical(105, 'Мазе', 'Sensor', 3, [assignment(1005, 32, 'Cellar sensor', 'tuya', 'Temperature Humidity Sensor', ['TemperatureMeasurement'])]),
    logical(106, 'Стар сензор', 'Sensor', null, [], { archivedAt: ago(40_000) }),
  ],
}
export const physicalDevices: PhysicalDeviceList = {
  canManage: true,
  devices: [{
    id: 21, name: 'Inverter In', provider: 'ewelink', manufacturer: 'eWeLink', model: 'PSF-X67', kind: 'SmartSwitch', roomId: null,
    capabilities: ['ActivePowerMeasurement'], endpoints: [], requiresEndpoint: false, logicalDeviceId: null, logicalDeviceName: null,
    logicalCreation: null, everAssigned: false,
  }],
}
export const propertyManagement: PropertyManagementView = {
  canCreate: false,
  properties: [{ id: 1, name: property.name, description: null, timeZone: property.timeZone, role: 'Owner', canManage: true, canDelete: true,
    rooms: 3, devices: 21, installations: 1, growattProfile: true }],
}

// History: hourly buckets of a logical device's measurement between `from` and `to` (a gap of three hours at night).
export function logicalHistory(id: number, search: URLSearchParams): LogicalHistory {
  const device = logicalDevices.devices.find(item => item.id === id) ?? logicalDevices.devices[0]
  const metric = (search.get('metric') ?? 'temperature') as LogicalHistory['metric']
  const resolution = (search.get('resolution') ?? 'hour') as LogicalHistory['resolution']
  const to = Date.parse(search.get('to') ?? new Date(now).toISOString())
  const from = Date.parse(search.get('from') ?? new Date(to - 86_400_000).toISOString())
  const step = resolution === 'day' ? 86_400_000 : 3_600_000
  const unit = metric === 'pvPower' || metric === 'activePower' ? 'W' : metric === 'humidity' ? '%' : '°C'
  const buckets: HistoryBucket[] = []
  for (let start = from, index = 0; start < to && index < 400; start += step, index += 1) {
    const hour = new Date(start).getUTCHours()
    const gap = resolution === 'hour' && hour >= 1 && hour < 4
    const value = unit === 'W' ? Math.max(0, Math.round(1800 * Math.sin(((hour - 5) / 12) * Math.PI))) : 18 + Math.round(3 * Math.sin(hour / 4) * 10) / 10
    buckets.push({
      start: new Date(start).toISOString(), end: new Date(start + step).toISOString(), date: null, durationSeconds: step / 1000,
      quality: gap ? 'noData' : 'complete', coverage: gap ? 0 : 1, coveredSeconds: gap ? 0 : step / 1000, sampleCount: gap ? 0 : 12,
      minimum: gap ? null : value * 0.9, maximum: gap ? null : value * 1.1, average: gap ? null : value, mean: gap ? null : value,
      firstObservedAt: null, lastObservedAt: null, lastValue: gap ? null : value, onSeconds: null, transitions: null,
      energy: unit === 'W' && !gap ? { status: 'estimated', basis: 'powerIntegration', wh: value, positiveWh: value, negativeWh: 0 } : null,
      provisional: start + step > now, flags: [],
    })
  }
  const current = device.current[0]
  return {
    logicalDeviceId: device.id, name: device.name, channelKey: 'main', metric, unit, aggregation: 'gauge', resolution,
    from: new Date(from).toISOString(), to: new Date(to).toISOString(), timeZone: property.timeZone, incompleteBelowCoverage: 0.9,
    segments: current ? [{ assignmentId: current.id, deviceId: current.deviceId, deviceName: current.deviceName, endpointId: null,
      from: current.validFrom, to: null, status: 'available', seriesId: 1, source: current.provider, alternativeSeriesIds: [] }] : [],
    points: null, buckets, nextAfter: null,
  }
}

// Energy: recorded power every 5 minutes (the Growatt cadence) over the requested window, per inverter endpoint.
export function telemetry(search: URLSearchParams): Point[] {
  const metric = search.get('metric')
  const endpoint = Number(search.get('endpointId') ?? 0)
  const from = Date.parse(search.get('from') ?? new Date(now - 3_600_000).toISOString())
  const to = Date.parse(search.get('to') ?? new Date(now).toISOString())
  const base: Record<string, Record<number, number>> = {
    pvPower: { 1: 1240, 2: 980 }, activePower: { 1: 610, 2: 450 }, batteryPower: { 1: 420, 2: 310 },
  }
  const watts = base[metric ?? '']?.[endpoint]
  if (watts === undefined) return []
  const points: Point[] = []
  const first = Math.ceil(from / 300_000) * 300_000
  for (let time = first, index = 0; time <= to; time += 300_000, index += 1) {
    // The battery charges in the first half of the window and discharges in the second.
    const value = metric === 'batteryPower' && time > (from + to) / 2 ? -watts / 2 : watts + Math.round(40 * Math.sin(index / 2))
    points.push({ observedAt: new Date(time).toISOString(), number: value, flag: null, code: null })
  }
  return points
}
