import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { alertsApi, type SignalCatalogEntry } from '../../shared/alerts'
import { ActionMenu } from '../../shared/ActionMenu'
import {
  automationsApi, type AutomationEpisode, type AutomationOverview, type AutomationRuleInput, type AutomationRuleView, type AutomationRun,
  type AutomationTarget,
} from '../../shared/automations'
import { AutomationEditor, emptyAutomation, validateAutomation } from './AutomationEditor'
import { AutomationsSection } from './AutomationsSection'
import { AutomationSettings } from './AutomationSettings'
import { useDeviceAutomation } from './DeviceAutomation'

const property = { id: 1, name: 'Countryside House', timeZone: 'Europe/Sofia' }

const target = (patch: Partial<AutomationTarget> & Pick<AutomationTarget, 'deviceId' | 'name'>): AutomationTarget => ({
  provider: 'ewelink', kind: 'SmartSwitch', publicId: `pub${patch.deviceId}`, eligible: true, ineligibleReason: null, allowAutomation: true,
  minOnMinutes: 0, minOffMinutes: 0, online: true, writesEnabled: true,
  capabilities: [{ operation: 'power', values: ['on', 'off'], range: null }],
  state: { power: 'off', mode: null, target: null, fan: null, observedAt: '2026-12-01T09:59:00Z' }, lastManualCommandAt: null, ...patch,
})
const boiler = target({ deviceId: 7, name: 'Boiler' })
const cooker = target({ deviceId: 8, name: 'Cooker', allowAutomation: false })
const altherma = target({ deviceId: 9, name: 'Altherma', provider: 'daikin', kind: 'HeatPump', eligible: false,
  ineligibleReason: 'Daikin Altherma heat pumps are read-only.' })
const devices = [boiler, cooker, altherma]

const rule: AutomationRuleView = {
  id: 3, propertyId: 1, name: 'Спиране на тока – изключи бойлер и печка', description: null, enabled: false, mode: 'simulate', effectiveMode: 'simulate',
  trigger: { kind: 'incident', incidentFamily: 'grid.outage', incidentEdge: 'opened' },
  actions: [{ deviceId: 7, operation: 'power', value: 'off' }, { deviceId: 8, operation: 'power', value: 'off' }],
  cooldownMinutes: 10, maxRunsPerHour: 4, priority: 50, templateCode: 'outage-shed-loads', revision: 1, createdAt: '2026-12-01T08:00:00Z',
  updatedAt: '2026-12-01T08:00:00Z', status: { phase: 'inactive', result: 'unknown', lastEvaluatedAt: null, lastFiredAt: null },
  warnings: ['Cooker does not allow automation yet; its actions are skipped.'],
}

const overview = (patch: Partial<AutomationOverview> = {}, settings: Partial<AutomationOverview['settings']> = {}): AutomationOverview => ({
  canManage: true, isOwner: true, rules: [rule], incidentFamilies: [{ key: 'grid.outage', label: 'Grid power unavailable' }], ...patch,
  settings: { live: false, stopped: false, stoppedAt: null, manualHoldMinutes: 60, ...settings },
})

const run = (patch: Partial<AutomationRun>): AutomationRun => ({
  id: 1, ruleId: 3, ruleName: rule.name, fireId: 'f1', occurredAt: '2026-12-01T10:05:00Z', triggerKind: 'incident',
  trigger: { summary: 'Incident “Grid power unavailable” opened', at: '2026-12-01T10:04:30Z' }, actionIndex: 0, deviceId: 7, deviceName: 'Boiler',
  operation: 'power', value: 'off', mode: 'simulate', result: 'wouldRun', reason: null, reasonDetail: null, resolvedAt: '2026-12-01T10:05:00Z', ...patch,
})

function show(node: ReactNode, path = '/properties/1/automations') {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={client}><MemoryRouter initialEntries={[path]}>{node}</MemoryRouter></QueryClientProvider>)
}

beforeEach(() => {
  vi.spyOn(automationsApi, 'episodes').mockResolvedValue([])
  vi.spyOn(automationsApi, 'templates').mockResolvedValue([])
  vi.spyOn(automationsApi, 'stats').mockResolvedValue([])
})
afterEach(() => vi.restoreAllMocks())

it('shows the simulation status, rules with their trigger and actions, and stops everything after confirmation', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview())
  vi.spyOn(automationsApi, 'devices').mockResolvedValue(devices)
  vi.spyOn(automationsApi, 'runs').mockResolvedValue([])
  vi.spyOn(alertsApi, 'catalog').mockResolvedValue([])
  const stop = vi.spyOn(automationsApi, 'stop').mockResolvedValue(undefined)
  show(<AutomationsSection property={property} />)

  expect(await screen.findByText('Автоматизации: само симулация')).toHaveAttribute('data-tone', 'warn')
  const row = (await screen.findAllByText(rule.name)).map(element => element.closest('tr')).find(Boolean)!
  expect(row).toHaveTextContent('Инцидент „Grid power unavailable“ се отвори')
  expect(row).toHaveTextContent('Boiler · eWeLink реле: изключи')
  expect(row).toHaveTextContent('Cooker · eWeLink реле: изключи')
  expect(row).toHaveTextContent('Симулация')
  expect(row).toHaveTextContent('Cooker does not allow automation yet')

  fireEvent.click(screen.getByRole('button', { name: 'Спри всички' }))
  const dialog = await screen.findByRole('dialog')
  expect(stop).not.toHaveBeenCalled()
  fireEvent.click(within(dialog).getByRole('button', { name: 'Спри всички' }))
  await waitFor(() => expect(stop).toHaveBeenCalledWith(1))
})

it('shows active and stopped states, and only an Owner resumes', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview({}, { live: true }))
  vi.spyOn(automationsApi, 'devices').mockResolvedValue(devices)
  vi.spyOn(automationsApi, 'runs').mockResolvedValue([])
  vi.spyOn(alertsApi, 'catalog').mockResolvedValue([])
  const first = show(<AutomationsSection property={property} />)
  expect(await screen.findByText('Автоматизации: активни')).toHaveAttribute('data-tone', 'ok')
  first.unmount()

  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview({ isOwner: false }, { stopped: true, stoppedAt: '2026-12-01T10:00:00Z' }))
  const second = show(<AutomationsSection property={property} />)
  expect(await screen.findByText('Спрени')).toHaveAttribute('data-tone', 'alarm')
  expect(screen.getByText(/спрени от 01\.12\.2026, 12:00/)).toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Пусни отново' })).not.toBeInTheDocument()
  expect(screen.queryByRole('button', { name: 'Спри всички' })).not.toBeInTheDocument()
  second.unmount()

  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview({}, { stopped: true }))
  const resume = vi.spyOn(automationsApi, 'resume').mockResolvedValue(undefined)
  show(<AutomationsSection property={property} />)
  fireEvent.click(await screen.findByRole('button', { name: 'Пусни отново' }))
  await waitFor(() => expect(resume).toHaveBeenCalledWith(1))
})

it('lists runs in local time with readable reasons and filters by rule, device and result', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview())
  vi.spyOn(automationsApi, 'devices').mockResolvedValue(devices)
  vi.spyOn(alertsApi, 'catalog').mockResolvedValue([])
  const runs = vi.spyOn(automationsApi, 'runs').mockResolvedValue([
    run({}),
    run({ id: 2, actionIndex: 1, deviceId: 8, deviceName: 'Cooker', result: 'skipped', reason: 'automationNotAllowed' }),
  ])
  show(<AutomationsSection property={property} />)
  const history = await screen.findByRole('region', { name: 'История на изпълненията' })
  const cells = await within(history).findAllByText('01.12.2026, 12:05')
  expect(cells).toHaveLength(2)
  expect(history).not.toHaveTextContent(/UTC|GMT/)
  expect(history).toHaveTextContent('Щеше да се изпълни')
  expect(history).toHaveTextContent('Пропуснато')
  expect(history).toHaveTextContent('Устройството не разрешава автоматизация')
  expect(history).toHaveTextContent('Инцидент (01.12.2026, 12:04)')

  fireEvent.change(within(history).getByLabelText('Резултат'), { target: { value: 'skipped' } })
  await waitFor(() => expect(runs).toHaveBeenLastCalledWith(1, { ruleId: undefined, deviceId: undefined, result: 'skipped' }, expect.anything()))
  fireEvent.change(within(history).getByLabelText('Устройство'), { target: { value: '8' } })
  fireEvent.change(within(history).getByLabelText('Правило'), { target: { value: '3' } })
  await waitFor(() => expect(runs).toHaveBeenLastCalledWith(1, { ruleId: 3, deviceId: 8, result: 'skipped' }, expect.anything()))
})

it('edits a schedule automation: only allowed devices can be chosen, live stays locked, and the rule is saved', async () => {
  expect(validateAutomation(emptyAutomation())).toEqual(['Дай име на автоматизацията.', 'Добави поне едно условие.', 'Добави поне едно действие.'])
  const create = vi.spyOn(automationsApi, 'create').mockResolvedValue({ id: 11 })
  const saved = vi.fn()
  show(<AutomationEditor property={property} overview={overview()} devices={devices} catalog={[] as SignalCatalogEntry[]} initial={emptyAutomation()}
    onSaved={saved} onCancel={() => undefined} />)

  expect(screen.getByRole('option', { name: /Изпълнение \(заключено\)/ })).toBeDisabled()
  expect(screen.getByText(/Изпълнението е заключено/)).toBeInTheDocument()
  fireEvent.change(screen.getByLabelText('Име'), { target: { value: 'Сутрешно изключване' } })
  fireEvent.click(screen.getByLabelText('График'))
  fireEvent.change(screen.getByLabelText('Час (чч:мм)'), { target: { value: '7:5' } })
  fireEvent.click(screen.getByLabelText('Сб'))
  fireEvent.click(screen.getByRole('button', { name: 'Добави действие' }))
  const action = within(screen.getByRole('group', { name: 'Действие 1' }))
  const device = action.getByLabelText('Устройство')
  expect(within(device).getByRole('option', { name: 'Boiler · eWeLink реле' })).toBeEnabled()
  expect(within(device).getByRole('option', { name: 'Cooker · eWeLink реле — автоматизацията не е разрешена' })).toBeDisabled()
  expect(within(device).queryByRole('option', { name: /Altherma/ })).not.toBeInTheDocument()
  expect(screen.getByText(/Разреши автоматизация/)).toBeInTheDocument()
  fireEvent.change(action.getByLabelText('Стойност'), { target: { value: 'off' } })

  fireEvent.click(screen.getByRole('button', { name: 'Запази' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('Въведи час във формат чч:мм')
  expect(create).not.toHaveBeenCalled()
  fireEvent.change(screen.getByLabelText('Час (чч:мм)'), { target: { value: '07:05' } })
  fireEvent.click(screen.getByRole('button', { name: 'Запази' }))
  await waitFor(() => expect(create).toHaveBeenCalled())
  expect(create.mock.calls[0]![1]).toMatchObject({
    name: 'Сутрешно изключване', mode: 'simulate',
    trigger: { kind: 'schedule', schedule: { time: '07:05', days: ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday'] } },
    actions: [{ deviceId: 7, operation: 'power', value: 'off' }],
  })
  await waitFor(() => expect(saved).toHaveBeenCalledWith('„Сутрешно изключване“ е създадена.'))
})

function DeviceMenu({ publicId, name }: { publicId: string; name: string }) {
  const automation = useDeviceAutomation(1, 'ewelink', publicId, name)
  return <div>{automation.badge}{automation.items.length > 0 && <ActionMenu label={`Действия за ${name}`} items={automation.items} />}{automation.dialog}</div>
}

it('lets an Owner allow automation for a device after confirmation and marks the card', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview())
  vi.spyOn(automationsApi, 'devices').mockResolvedValue(devices)
  const setDevice = vi.spyOn(automationsApi, 'setDevice').mockResolvedValue(undefined)
  show(<><DeviceMenu publicId="pub8" name="Cooker" /><DeviceMenu publicId="pub7" name="Boiler" /></>)

  // Boiler already allows automation: it carries the icon.
  expect(await screen.findByRole('img', { name: 'Автоматизацията е разрешена' })).toBeInTheDocument()
  fireEvent.click(screen.getByRole('button', { name: 'Действия за Cooker' }))
  const item = screen.getByRole('menuitemcheckbox', { name: /Разреши автоматизация/ })
  expect(item).toHaveAttribute('aria-checked', 'false')
  fireEvent.click(item)
  const dialog = await screen.findByRole('dialog')
  expect(dialog).toHaveTextContent('само симулират')
  expect(setDevice).not.toHaveBeenCalled()
  fireEvent.click(within(dialog).getByRole('button', { name: 'Разреши' }))
  await waitFor(() => expect(setDevice).toHaveBeenCalledWith(1, 8, true))

  // Turning it off needs no confirmation.
  fireEvent.click(screen.getByRole('button', { name: 'Действия за Boiler' }))
  fireEvent.click(screen.getByRole('menuitemcheckbox', { name: /Разреши автоматизация/ }))
  await waitFor(() => expect(setDevice).toHaveBeenCalledWith(1, 7, false))
})

it('offers no automation item to non-owners or for read-only equipment', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview({ isOwner: false }))
  vi.spyOn(automationsApi, 'devices').mockResolvedValue(devices)
  show(<><DeviceMenu publicId="pub8" name="Cooker" /><DeviceMenu publicId="pub9" name="Altherma" /></>)
  expect(await screen.findByRole('img', { name: 'Автоматизацията е разрешена' }).catch(() => null)).toBeNull()
  expect(screen.queryByRole('button', { name: /Действия за/ })).not.toBeInTheDocument()
})

it('turns live execution on only for an Owner and only after confirming the consequences', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview())
  const setLive = vi.spyOn(automationsApi, 'setLive').mockResolvedValue(undefined)
  const owner = show(<AutomationSettings property={property} />)
  const toggle = await screen.findByRole('switch', { name: /Реално изпълнение/ })
  expect(toggle).not.toBeChecked()
  fireEvent.click(toggle)
  const dialog = await screen.findByRole('dialog')
  expect(dialog).toHaveTextContent('реални команди')
  expect(setLive).not.toHaveBeenCalled()
  fireEvent.click(within(dialog).getByRole('button', { name: 'Включи реалното изпълнение' }))
  await waitFor(() => expect(setLive).toHaveBeenCalledWith(1, true))
  owner.unmount()

  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview({ isOwner: false }))
  show(<AutomationSettings property={property} />)
  expect(await screen.findByRole('switch', { name: /Реално изпълнение/ })).toBeDisabled()
  expect(screen.getByText(/Само Owner/)).toBeInTheDocument()
})

const climate = target({ deviceId: 20, name: 'Bedroom AC', provider: 'daikin', kind: 'AirConditioner', publicId: 'dk',
  capabilities: [{ operation: 'power', values: ['on', 'off'], range: null }, { operation: 'fan', values: ['auto', 'quiet'], range: { min: 1, max: 5, step: 1 } },
    { operation: 'target', values: [], range: { min: 16, max: 30, step: 0.5 } }] })
const voltage: SignalCatalogEntry = {
  key: 'm:d1:ac:gridVoltage', label: 'Growatt master · AC input voltage', signal: { kind: 'measurement', deviceId: 1, endpointKey: 'ac', metric: 'gridVoltage' },
  deviceId: 1, deviceName: 'Growatt master', endpointName: null, provider: 'growatt', valueType: 'number', unit: 'V',
  operators: ['lessThan', 'lessThanOrEqual', 'greaterThan', 'greaterThanOrEqual', 'equals', 'notEquals'], states: [], samplingSeconds: 300,
  suggestedFreshnessSeconds: 900, number: 230, flag: null, text: null, observedAt: '2026-12-04T20:00:00Z',
}
const gridCondition = (operator: 'lessThanOrEqual' | 'greaterThan', number: number) => ({ operator: 'and' as const, children: [{ condition: {
  id: 'c1', signals: [voltage.signal], aggregation: 'single' as const, operator, number, unit: 'V', freshnessSeconds: 900 } }] })
const template: AutomationRuleInput = {
  name: 'Отпадане на мрежата', enabled: false, mode: 'simulate', templateCode: 'grid-outage-episode',
  trigger: { kind: 'condition', condition: gridCondition('lessThanOrEqual', 10), holdSeconds: 120, recoverySeconds: 60 },
  endTrigger: { kind: 'condition', condition: gridCondition('greaterThan', 180), holdSeconds: 300, recoverySeconds: 0 },
  actions: [{ deviceId: 7, operation: 'power', value: 'off', restore: 'restorePrevious' }, { deviceId: 8, operation: 'power', value: 'off', restore: 'none' },
    { deviceId: 20, operation: 'fan', value: 'quiet', restore: 'restorePrevious' },
    { deviceId: 20, operation: 'target', value: '-2', relative: true, restore: 'restorePrevious' }],
  steps: [{ name: 'Батерия под 50%', enabled: false, holdSeconds: 120, condition: gridCondition('lessThanOrEqual', 10), actions: [] }],
  cooldownMinutes: 0, maxRunsPerHour: 4, priority: 50, restoreStepSeconds: 45, recoveryLabel: 'стабилна мрежа',
  notifications: { onStart: true, onEnd: true, onProblem: true },
}
const episode: AutomationEpisode = {
  id: 5, ruleId: 3, ruleName: 'Отпадане на мрежата', mode: 'live', status: 'active', startedAt: '2026-12-04T20:14:00Z', endDetectedAt: null,
  closedAt: null, closeReason: null, interruptions: 0, recoveryLabel: 'стабилна мрежа', endHoldSeconds: 300,
  entries: [
    { deviceId: 7, deviceName: 'Бойлер', operation: 'power', stage: 0, before: 'on', applied: 'off', appliedAt: '2026-12-04T20:14:00Z', restore: 'restorePrevious',
      restoreValue: null, status: 'applied', reason: null, attempts: 0, restoredValue: null, restoredAt: null },
    { deviceId: 8, deviceName: 'Печка', operation: 'power', stage: 0, before: 'on', applied: 'off', appliedAt: '2026-12-04T20:14:00Z', restore: 'none',
      restoreValue: null, status: 'applied', reason: null, attempts: 0, restoredValue: null, restoredAt: null },
  ],
}

it('shows an active episode banner and the episode history with before, applied and restore for each device', async () => {
  vi.spyOn(Date, 'now').mockReturnValue(Date.parse('2026-12-04T20:30:00Z'))
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview({ episodes: [episode] }))
  vi.spyOn(automationsApi, 'devices').mockResolvedValue(devices)
  vi.spyOn(automationsApi, 'runs').mockResolvedValue([])
  vi.spyOn(alertsApi, 'catalog').mockResolvedValue([])
  vi.spyOn(automationsApi, 'episodes').mockResolvedValue([episode, { ...episode, id: 4, status: 'closed', startedAt: '2026-12-03T18:00:00Z',
    endDetectedAt: '2026-12-03T18:40:00Z', closedAt: '2026-12-03T18:42:00Z', interruptions: 1, entries: [
      { ...episode.entries[0]!, status: 'not_restored', reason: 'manualChange' },
      { ...episode.entries[1]!, status: 'kept', reason: 'restoreNone' },
    ] }])
  show(<AutomationsSection property={property} />)
  expect(await screen.findByText('Отпадане на мрежата от 22:14 · изключени: Бойлер, Печка · ще се върнат 5 мин след стабилна мрежа'))
    .toBeInTheDocument()
  const history = await screen.findByRole('region', { name: 'Епизоди' })
  const closed = within(history).getAllByRole('region').find(card => card.textContent?.includes('Приключен'))!
  expect(closed).toHaveTextContent('Начало 03.12.2026, 20:00 → край 03.12.2026, 20:40 → върнато 03.12.2026, 20:42')
  expect(closed).toHaveTextContent('връщането е прекъснато 1×')
  const boiler = (await within(closed).findByText('Бойлер · eWeLink реле')).closest('tr')!
  expect(boiler).toHaveTextContent('Захранване')
  expect(boiler).toHaveTextContent('Върни предишното')
  expect(boiler).toHaveTextContent('Не е върнато · Устройството е променено ръчно по време на епизода')
  expect(within(closed).getByText('Печка · eWeLink реле').closest('tr')).toHaveTextContent('Оставено · Настроено да не се връща')
  expect(history).not.toHaveTextContent(/UTC|GMT/)
})

it('opens the grid outage template as an editable draft with restore modes, start and end, and saves it', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview({ rules: [] }))
  vi.spyOn(automationsApi, 'devices').mockResolvedValue([...devices, climate])
  vi.spyOn(automationsApi, 'runs').mockResolvedValue([])
  vi.spyOn(alertsApi, 'catalog').mockResolvedValue([voltage])
  vi.spyOn(automationsApi, 'templates').mockResolvedValue([template])
  const create = vi.spyOn(automationsApi, 'create').mockResolvedValue({ id: 12 })
  // The alert templates link here with ?automationTemplate=grid-outage.
  show(<AutomationsSection property={property} />, '/properties/1/automations?automationTemplate=grid-outage')
  expect(await screen.findByRole('heading', { name: 'Нова автоматизация' })).toBeInTheDocument()
  expect(screen.getByLabelText('Име')).toHaveValue('Отпадане на мрежата')
  expect(screen.getByLabelText(/Епизод с връщане/)).toBeChecked()
  expect(screen.getByRole('group', { name: 'Начало' })).toBeInTheDocument()
  expect(screen.getByRole('group', { name: 'Край' })).toBeInTheDocument()
  const restore = (index: number) => within(screen.getByRole('group', { name: `Действие ${index}` })).getByLabelText('При възстановяване')
  expect(restore(1)).toHaveValue('restorePrevious')
  expect(restore(2)).toHaveValue('none')
  expect(within(screen.getByRole('group', { name: 'Действие 4' })).getByLabelText('Относително към целта преди епизода')).toBeChecked()
  expect(screen.getByLabelText('Стъпката е включена')).not.toBeChecked()

  // A specific restore shows its value field.
  fireEvent.change(restore(2), { target: { value: 'setSpecific' } })
  const specific = within(screen.getByRole('group', { name: 'Действие 2' })).getByLabelText('Стойност при връщане')
  fireEvent.change(specific, { target: { value: 'on' } })
  fireEvent.change(screen.getByLabelText('Пауза между устройствата при връщане (сек)'), { target: { value: '60' } })
  fireEvent.click(screen.getByRole('button', { name: 'Запази' }))
  await waitFor(() => expect(create).toHaveBeenCalled())
  expect(create.mock.calls[0]![1]).toMatchObject({
    name: 'Отпадане на мрежата', enabled: false, mode: 'simulate', restoreStepSeconds: 60,
    endTrigger: { kind: 'condition', holdSeconds: 300 },
    actions: [{ deviceId: 7, restore: 'restorePrevious' }, { deviceId: 8, restore: 'setSpecific', restoreValue: 'on' }, { deviceId: 20, operation: 'fan' },
      { deviceId: 20, operation: 'target', value: '-2', relative: true }],
  })
})

it('builds an episode rule by hand: end trigger, restore mode per action and validation', async () => {
  const create = vi.spyOn(automationsApi, 'create').mockResolvedValue({ id: 13 })
  show(<AutomationEditor property={property} overview={overview()} devices={devices} catalog={[voltage]} initial={emptyAutomation()}
    onSaved={() => undefined} onCancel={() => undefined} />)
  expect(screen.queryByLabelText('При възстановяване')).not.toBeInTheDocument()
  fireEvent.click(screen.getByLabelText(/Епизод с връщане/))
  fireEvent.change(screen.getByLabelText('Име'), { target: { value: 'Ръчно' } })
  const start = within(screen.getByRole('group', { name: 'Начало' }))
  fireEvent.click(start.getByRole('button', { name: 'Add condition' }))
  fireEvent.click(screen.getByRole('button', { name: 'Добави действие' }))
  fireEvent.click(screen.getByRole('button', { name: 'Запази' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('Край: Добави поне едно условие.')
  const end = within(screen.getByRole('group', { name: 'Край' }))
  fireEvent.click(end.getByLabelText('График'))
  const action = within(screen.getByRole('group', { name: 'Действие 1' }))
  expect(action.getByLabelText('При възстановяване')).toHaveValue('restorePrevious')
  fireEvent.change(action.getByLabelText('При възстановяване'), { target: { value: 'none' } })
  fireEvent.click(screen.getByRole('button', { name: 'Запази' }))
  await waitFor(() => expect(create).toHaveBeenCalled())
  expect(create.mock.calls[0]![1]).toMatchObject({ endTrigger: { kind: 'schedule' }, actions: [{ deviceId: 7, restore: 'none' }] })
})

const surplus: AutomationRuleInput = {
  ...template, name: 'Излишък от солар → бойлер', templateCode: 'solar-surplus-episode', cooldownMinutes: 30, priority: 10, steps: [],
  actions: [{ deviceId: 7, operation: 'power', value: 'on', restore: 'restorePrevious', check: { delaySeconds: 180, fallbackPowerWatts: 2000, watches: [
    { label: 'Внос от мрежата (AC вход)', signals: [voltage.signal], direction: 'rise', maxChangeFraction: 0.5 },
    { label: 'Разреждане на батерията', signals: [voltage.signal], direction: 'fall', maxChangeFraction: 0.5 },
  ] } }],
  notifications: { onStart: false, onEnd: false, onProblem: true }, recoveryLabel: 'край на излишъка',
  options: { window: { from: '10:00', to: '16:00', sun: true, afterSunriseMinutes: 60, beforeSunsetMinutes: 60 }, yieldTo: ['template:grid-outage-episode'],
    minActiveMinutes: 20, effectBackoffMinutes: 60 },
}

it('opens the solar surplus template with its effect check, window, yield and minimum time, and saves the changes', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview({ rules: [] }))
  vi.spyOn(automationsApi, 'devices').mockResolvedValue(devices)
  vi.spyOn(automationsApi, 'runs').mockResolvedValue([])
  vi.spyOn(alertsApi, 'catalog').mockResolvedValue([voltage])
  vi.spyOn(automationsApi, 'templates').mockResolvedValue([template, surplus])
  vi.spyOn(automationsApi, 'stats').mockResolvedValue([])
  const create = vi.spyOn(automationsApi, 'create').mockResolvedValue({ id: 14 })
  show(<AutomationsSection property={property} />, '/properties/1/automations?automationTemplate=solar-surplus')
  expect(await screen.findByRole('heading', { name: 'Нова автоматизация' })).toBeInTheDocument()
  expect(screen.getByLabelText('Име')).toHaveValue('Излишък от солар → бойлер')
  const effect = screen.getByRole('group', { name: 'Проверка на ефекта' })
  expect(within(effect).getByLabelText('След (мин)')).toHaveValue(3)
  expect(effect).toHaveTextContent('Внос от мрежата (AC вход) (Growatt master · AC input voltage) не бива да се вдигне с повече от')
  expect(within(effect).getByLabelText('Разреждане на батерията: % от мощността')).toHaveValue(50)
  const options = screen.getByRole('group', { name: 'Настройки на епизода' })
  expect(within(options).getByLabelText(/По слънцето/)).toBeChecked()
  expect(options).toHaveTextContent('Имотът няма координати')
  expect(within(options).getByLabelText('Всяко правило „Отпадане на мрежата“ от шаблона')).toBeChecked()
  expect(within(options).getByLabelText('Минимум включен епизод (мин)')).toHaveValue(20)

  fireEvent.change(within(effect).getByLabelText('Внос от мрежата (AC вход): % от мощността'), { target: { value: '40' } })
  fireEvent.change(within(options).getByLabelText('Изчакване след неуспешна проверка (мин)'), { target: { value: '90' } })
  fireEvent.click(screen.getByRole('button', { name: 'Запази' }))
  await waitFor(() => expect(create).toHaveBeenCalled())
  expect(create.mock.calls[0]![1]).toMatchObject({
    name: 'Излишък от солар → бойлер', enabled: false, mode: 'simulate',
    options: { minActiveMinutes: 20, effectBackoffMinutes: 90, yieldTo: ['template:grid-outage-episode'] },
    actions: [{ deviceId: 7, value: 'on', check: { delaySeconds: 180, watches: [{ maxChangeFraction: 0.4 }, { maxChangeFraction: 0.5 }] } }],
  })
})

it('shows episode statistics, the effect check outcome and the property coordinates', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview({ rules: [{ ...rule, ...surplus, id: 3, revision: 1 } as AutomationRuleView] },
    { latitude: 42.69751, longitude: 23.32415 }))
  vi.spyOn(automationsApi, 'devices').mockResolvedValue(devices)
  vi.spyOn(automationsApi, 'runs').mockResolvedValue([])
  vi.spyOn(alertsApi, 'catalog').mockResolvedValue([voltage])
  const period = { from: '2026-12-06T22:00:00Z', to: '2026-12-07T22:00:00Z', episodes: 2, hours: 1.5, estimatedKwh: 3 }
  vi.spyOn(automationsApi, 'stats').mockResolvedValue([{ ruleId: 3, ruleName: surplus.name, templateCode: 'solar-surplus-episode', mode: 'simulate',
    today: period, week: { ...period, episodes: 5, hours: 4.25, estimatedKwh: 8.5 } }])
  vi.spyOn(automationsApi, 'episodes').mockResolvedValue([{ ...episode, id: 9, ruleName: surplus.name, status: 'closed', closedAt: '2026-12-04T20:20:00Z',
    closeReason: 'effectFailed', effectStatus: 'failed', effectDetail: 'Внос от мрежата (AC вход): +1310 W (граница 1200 W)', loadWatts: 2400, entries: [] }])
  show(<AutomationsSection property={property} />)
  expect(await screen.findByText('Днес: 2 епизода · 1,5 ч · ~3 kWh; седмица: 5 епизода · 4,3 ч · ~8,5 kWh (симулация)')).toBeInTheDocument()
  const history = await screen.findByRole('region', { name: 'Епизоди' })
  expect(history).toHaveTextContent('няма ефект, правилото изчаква')
  expect(history).toHaveTextContent('Проверката на ефекта не мина: Внос от мрежата (AC вход): +1310 W (граница 1200 W)')
  expect(history).toHaveTextContent('мощност 2400 W')
})

it('saves the property coordinates for sun-based windows', async () => {
  vi.spyOn(automationsApi, 'overview').mockResolvedValue(overview())
  const save = vi.spyOn(automationsApi, 'setLocation').mockResolvedValue(undefined)
  show(<AutomationSettings property={property} />)
  fireEvent.change(await screen.findByLabelText('Географска ширина'), { target: { value: '42,69751' } })
  fireEvent.change(screen.getByLabelText('Географска дължина'), { target: { value: '23.32415' } })
  fireEvent.click(screen.getByRole('button', { name: 'Запази координатите' }))
  await waitFor(() => expect(save).toHaveBeenCalledWith(1, 42.69751, 23.32415))
  expect(await screen.findByText('Координатите са запазени.')).toBeInTheDocument()
})
