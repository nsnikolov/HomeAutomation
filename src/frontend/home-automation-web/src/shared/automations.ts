// Automation rules (stage 1): trigger + safeguards + device actions. Simulation is the default; nothing here sends a device command
// directly. Commands are sent only by the server, in live mode, after every safeguard passes.
import type { ConditionEvidence, RuleGroup, RulePhase, Truth } from './alerts'

export type AutomationMode = 'simulate' | 'live'
export type AutomationTriggerKind = 'condition' | 'incident' | 'schedule'
export type IncidentEdge = 'opened' | 'resolved'
export type AutomationResult = 'wouldRun' | 'sent' | 'confirmed' | 'failed' | 'skipped'
export type Operation = 'power' | 'mode' | 'target' | 'fan'
export type Weekday = 'monday' | 'tuesday' | 'wednesday' | 'thursday' | 'friday' | 'saturday' | 'sunday'

export type AutomationSchedule = { time: string; days: Weekday[] }
export type AutomationTrigger = {
  kind: AutomationTriggerKind; condition?: RuleGroup | null; holdSeconds?: number; recoverySeconds?: number
  incidentFamily?: string | null; incidentEdge?: IncidentEdge | null; schedule?: AutomationSchedule | null
}
export type AutomationAction = { deviceId: number; operation: Operation; value: string }
export type AutomationRuleInput = {
  name: string; description?: string | null; enabled: boolean; mode: AutomationMode; trigger: AutomationTrigger; actions: AutomationAction[]
  cooldownMinutes: number; maxRunsPerHour: number; priority: number; templateCode?: string | null; expectedRevision?: number | null
}
export type AutomationRuleView = Omit<AutomationRuleInput, 'expectedRevision'> & {
  id: number; propertyId: number; effectiveMode: AutomationMode; revision: number; createdAt: string; updatedAt: string
  status: { phase: RulePhase; result: Truth; lastEvaluatedAt: string | null; lastFiredAt: string | null }
  warnings: string[]
}
export type AutomationSettings = { live: boolean; stopped: boolean; stoppedAt: string | null; manualHoldMinutes: number }
export type AutomationOverview = {
  canManage: boolean; isOwner: boolean; settings: AutomationSettings; rules: AutomationRuleView[]
  incidentFamilies: { key: string; label: string }[]
}
export type AutomationCapability = { operation: Operation; values: string[]; range: { min: number; max: number; step: number } | null }
export type AutomationTarget = {
  deviceId: number; name: string; provider: string; kind: string; publicId: string | null; eligible: boolean; ineligibleReason: string | null
  allowAutomation: boolean; minOnMinutes: number; minOffMinutes: number; online: boolean; writesEnabled: boolean
  capabilities: AutomationCapability[]
  state: { power: string | null; mode: string | null; target: number | null; fan: string | null; observedAt: string | null }
  lastManualCommandAt: string | null
}
export type AutomationRun = {
  id: number; ruleId: number; ruleName: string; fireId: string; occurredAt: string; triggerKind: AutomationTriggerKind
  trigger: { summary: string; evidence?: ConditionEvidence[] | null; at?: string | null; incidentId?: number | null } | null
  actionIndex: number; deviceId: number; deviceName: string; operation: Operation; value: string; mode: AutomationMode
  result: AutomationResult; reason: string | null; reasonDetail: string | null; resolvedAt: string | null
}
export type RunFilters = { ruleId?: number; deviceId?: number; result?: string }

export class AutomationApiError extends Error {
  constructor(public readonly status: number, message: string) {
    super(message)
  }
}

async function call<T>(path: string, options: RequestInit = {}): Promise<T> {
  const response = await fetch(`/api/v1${path}`, {
    ...options, headers: { Accept: 'application/json', ...options.headers }, credentials: 'same-origin',
  })
  if (!response.ok) {
    const problem: { title?: unknown } | null = await response.json().catch(() => null)
    const fallback = response.status === 503 ? 'Автоматизациите ще са налични след миграция 027 на базата.'
      : response.status === 403 ? 'Нямаш права за това действие.'
        : response.status === 409 ? 'Някой промени това междувременно. Презареди и опитай пак.' : `Заявката не успя (${response.status}).`
    throw new AutomationApiError(response.status, typeof problem?.title === 'string' && problem.title ? problem.title : fallback)
  }
  return response.status === 204 ? undefined as T : await response.json() as T
}

async function send<T>(path: string, method: 'POST' | 'PUT' | 'DELETE', body?: object) {
  const token = await call<{ token: string }>('/session/csrf')
  return call<T>(path, {
    method, headers: { 'X-CSRF-TOKEN': token.token, ...(body && { 'Content-Type': 'application/json' }) },
    body: body && JSON.stringify(body),
  })
}

const base = (property: number) => `/properties/${property}/automations`
const resultParam: Record<string, string> = { wouldRun: 'would_run', sent: 'sent', confirmed: 'confirmed', failed: 'failed', skipped: 'skipped' }

export const automationsApi = {
  overview: (property: number, signal?: AbortSignal) => call<AutomationOverview>(base(property), { signal }),
  devices: (property: number, signal?: AbortSignal) => call<AutomationTarget[]>(`${base(property)}/devices`, { signal }),
  runs: (property: number, filters: RunFilters, signal?: AbortSignal) => {
    const params = new URLSearchParams()
    if (filters.ruleId) params.set('ruleId', String(filters.ruleId))
    if (filters.deviceId) params.set('deviceId', String(filters.deviceId))
    if (filters.result) params.set('result', resultParam[filters.result] ?? filters.result)
    const query = params.toString()
    return call<AutomationRun[]>(`${base(property)}/runs${query ? `?${query}` : ''}`, { signal })
  },
  create: (property: number, input: AutomationRuleInput) => send<{ id: number }>(base(property), 'POST', input),
  update: (property: number, rule: number, input: AutomationRuleInput) => send<void>(`${base(property)}/${rule}`, 'PUT', input),
  setEnabled: (property: number, rule: number, enabled: boolean, expectedRevision: number) =>
    send<void>(`${base(property)}/${rule}/enabled`, 'POST', { enabled, expectedRevision }),
  remove: (property: number, rule: number, revision: number) => send<void>(`${base(property)}/${rule}?revision=${revision}`, 'DELETE'),
  examples: (property: number) => send<{ id: number }>(`${base(property)}/examples`, 'POST'),
  stop: (property: number) => send<void>(`${base(property)}/stop`, 'POST'),
  resume: (property: number) => send<void>(`${base(property)}/resume`, 'POST'),
  setLive: (property: number, live: boolean) => send<void>(`${base(property)}/live`, 'PUT', { live, confirmed: live }),
  setDevice: (property: number, device: number, allowAutomation: boolean) =>
    send<void>(`${base(property)}/devices/${device}`, 'PUT', { allowAutomation, confirmed: allowAutomation }),
}

export const automationKeys = {
  all: (property: number) => ['property', property, 'automations'] as const,
  devices: (property: number) => ['property', property, 'automations', 'devices'] as const,
}

export const operationLabels: Record<Operation, string> = { power: 'Захранване', mode: 'Режим', target: 'Целева температура', fan: 'Вентилатор' }

export const resultLabels: Record<AutomationResult, string> = {
  wouldRun: 'Щеше да се изпълни', sent: 'Изпратено', confirmed: 'Потвърдено', failed: 'Неуспешно', skipped: 'Пропуснато',
}

/** Readable reasons for skipped and failed actions; unknown codes are shown as they are. */
export const reasonLabels: Record<string, string> = {
  stopped: 'Автоматизациите са спрени',
  deviceMissing: 'Устройството вече не е в имота',
  unsupportedTarget: 'Устройството е само за четене',
  automationNotAllowed: 'Устройството не разрешава автоматизация',
  unsupportedOperation: 'Устройството не поддържа тази операция или стойност',
  deviceOffline: 'Устройството е офлайн',
  writesDisabled: 'Записът към устройството е изключен',
  staleData: 'Данните на тригера са стари',
  staleDeviceState: 'Състоянието на устройството е старо',
  alreadyInState: 'Устройството вече е в желаното състояние',
  manualOverride: 'Скорошна ръчна команда има предимство',
  minOnTime: 'Минималното време включено не е изтекло',
  minOffTime: 'Минималното време изключено не е изтекло',
  cooldown: 'Пауза между изпълненията',
  maxRunsPerHour: 'Достигнат е лимитът изпълнения на час',
  conflict: 'Конфликт с правило с по-висок приоритет',
  duplicate: 'Същото действие от правило с по-висок приоритет',
  dispatchFailed: 'Командата не беше приета',
  notConfirmed: 'Състоянието не се смени след командата',
}

export const weekdays: { value: Weekday; label: string }[] = [
  { value: 'monday', label: 'Пн' }, { value: 'tuesday', label: 'Вт' }, { value: 'wednesday', label: 'Ср' }, { value: 'thursday', label: 'Чт' },
  { value: 'friday', label: 'Пт' }, { value: 'saturday', label: 'Сб' }, { value: 'sunday', label: 'Нд' },
]

export function actionText(action: AutomationAction, devices: Map<number, string>) {
  const device = devices.get(action.deviceId) ?? `Устройство ${action.deviceId}`
  if (action.operation === 'power') return `${device}: ${action.value === 'on' ? 'включи' : 'изключи'}`
  if (action.operation === 'target') return `${device}: цел ${action.value} °C`
  return `${device}: ${operationLabels[action.operation].toLowerCase()} ${action.value}`
}

export function triggerText(trigger: AutomationTrigger, families: Map<string, string>, conditionText: (group: RuleGroup) => string) {
  if (trigger.kind === 'schedule' && trigger.schedule) {
    const days = trigger.schedule.days.length === 7 ? 'всеки ден'
      : weekdays.filter(day => trigger.schedule!.days.includes(day.value)).map(day => day.label).join(', ')
    return `В ${trigger.schedule.time} (${days})`
  }
  if (trigger.kind === 'incident')
    return `Инцидент „${families.get(trigger.incidentFamily ?? '') ?? trigger.incidentFamily}“ ${trigger.incidentEdge === 'resolved' ? 'се затвори' : 'се отвори'}`
  const hold = (trigger.holdSeconds ?? 0) > 0 ? ` поне ${Math.round((trigger.holdSeconds ?? 0) / 60)} мин` : ''
  return trigger.condition ? `Когато ${conditionText(trigger.condition)}${hold}` : 'Условие'
}
