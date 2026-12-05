import { useId, useMemo, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { conditions, signalIndex, type RuleGroup, type SignalCatalogEntry, type SignalIndex } from '../../shared/alerts'
import {
  AutomationApiError, automationsApi, operationLabels, restoreLabels, templateCodes, weekdays, type AutomationAction, type AutomationEffectCheck,
  type AutomationMode, type AutomationOverview, type AutomationRuleInput, type AutomationStep, type AutomationTarget, type AutomationTrigger,
  type AutomationTriggerKind, type EpisodeOptions, type Operation, type RestoreMode,
} from '../../shared/automations'
import type { Property } from '../../shared/types'
import { Button, Card, Input } from '../../shared/ui'
import { GroupEditor } from '../alerts/RuleEditor'
import { deviceLabel } from '../../shared/deviceLabels'

export function emptyAutomation(): AutomationRuleInput {
  return {
    name: '', description: null, enabled: false, mode: 'simulate',
    trigger: { kind: 'condition', condition: { operator: 'and', children: [] }, holdSeconds: 300, recoverySeconds: 300 },
    actions: [], cooldownMinutes: 30, maxRunsPerHour: 4, priority: 0,
  }
}

const minutes = (value: string) => Math.max(0, Math.round(Number(value) * 60) || 0)
const timePattern = /^([01]\d|2[0-3]):[0-5]\d$/
const maxActions = 12
const maxSteps = 4
const emptyGroup: RuleGroup = { operator: 'and', children: [] }

function triggerErrors(trigger: AutomationTrigger, prefix = ''): string[] {
  const errors: string[] = []
  if (trigger.kind === 'condition' && conditions(trigger.condition ?? emptyGroup).length === 0) errors.push(`${prefix}Добави поне едно условие.`)
  if (trigger.kind === 'incident' && !trigger.incidentFamily) errors.push(`${prefix}Избери инцидента, който стартира правилото.`)
  if (trigger.kind === 'schedule' && !timePattern.test(trigger.schedule?.time ?? '')) errors.push(`${prefix}Въведи час във формат чч:мм, например 07:30.`)
  if (trigger.kind === 'schedule' && !(trigger.schedule?.days.length)) errors.push(`${prefix}Избери поне един ден.`)
  return errors
}

/** Problems the editor explains before asking the server, which validates everything again. */
export function validateAutomation(input: AutomationRuleInput): string[] {
  const errors: string[] = []
  if (!input.name.trim()) errors.push('Дай име на автоматизацията.')
  errors.push(...triggerErrors(input.trigger))
  if (input.endTrigger) errors.push(...triggerErrors(input.endTrigger, 'Край: '))
  if (input.actions.length === 0) errors.push('Добави поне едно действие.')
  const all = [...input.actions, ...(input.steps ?? []).flatMap(step => step.actions)]
  if (all.some(action => !action.value)) errors.push('Всяко действие има нужда от стойност.')
  if (all.some(action => action.restore === 'setSpecific' && !action.restoreValue)) errors.push('Задай стойност за връщане при „Задай конкретно“.')
  const window = input.options?.window
  if (window && (!timePattern.test(window.from) || !timePattern.test(window.to) || window.from >= window.to))
    errors.push('Часовият прозорец има нужда от начало преди края, във формат чч:мм.')
  ;(input.steps ?? []).forEach((step, index) => {
    if (step.enabled && step.actions.length === 0) errors.push(`Стъпка ${index + 1}: добави действие или я изключи.`)
    if (conditions(step.condition).length === 0) errors.push(`Стъпка ${index + 1}: добави условие.`)
  })
  return errors
}

function triggerFor(kind: AutomationTriggerKind, families: AutomationOverview['incidentFamilies']): AutomationTrigger {
  if (kind === 'incident') return { kind, incidentFamily: families[0]?.key ?? null, incidentEdge: 'opened' }
  if (kind === 'schedule') return { kind, schedule: { time: '07:00', days: ['monday', 'tuesday', 'wednesday', 'thursday', 'friday'] } }
  return { kind, condition: { operator: 'and', children: [] }, holdSeconds: 300, recoverySeconds: 300 }
}

/** The first value a device advertises for an operation. */
function defaultValue(device: AutomationTarget | undefined, operation: Operation) {
  const capability = device?.capabilities.find(item => item.operation === operation)
  if (!capability) return ''
  if (operation === 'power') return 'off'
  return capability.values[0] ?? (capability.range ? String(capability.range.min) : '')
}

function nextConditionId(group: RuleGroup) {
  const used = new Set(conditions(group).map(condition => condition.id))
  let next = 1
  while (used.has(`c${next}`)) next++
  return `c${next}`
}

type Props = {
  property: Property; overview: AutomationOverview; devices: AutomationTarget[]; catalog: SignalCatalogEntry[]; initial: AutomationRuleInput
  ruleId?: number; revision?: number; onSaved: (message: string) => void; onCancel: () => void
}

export function AutomationEditor({ property, overview, devices, catalog, initial, ruleId, revision, onSaved, onCancel }: Props) {
  const hintId = useId()
  const [input, setInput] = useState<AutomationRuleInput>(initial)
  const [shownErrors, setShownErrors] = useState<string[]>([])
  const index = useMemo(() => signalIndex(catalog), [catalog])
  const live = overview.settings.live
  const episode = !!input.endTrigger
  const save = useMutation({
    mutationFn: async () => {
      if (ruleId === undefined) await automationsApi.create(property.id, input)
      else await automationsApi.update(property.id, ruleId, { ...input, expectedRevision: revision })
    },
    onSuccess: () => onSaved(ruleId === undefined ? `„${input.name.trim()}“ е създадена.` : `„${input.name.trim()}“ е запазена.`),
  })
  const update = (patch: Partial<AutomationRuleInput>) => setInput(current => ({ ...current, ...patch }))
  const steps = input.steps ?? []
  const setStep = (at: number, step: AutomationStep | null) =>
    update({ steps: step ? steps.map((item, position) => position === at ? step : item) : steps.filter((_, position) => position !== at) })

  function submit() {
    const errors = validateAutomation(input)
    if (errors.length) { setShownErrors(errors); return }
    setShownErrors([])
    save.mutate()
  }

  return <Card className="rule-editor automation-editor">
    <h2>{ruleId === undefined ? 'Нова автоматизация' : `Редактиране: ${initial.name}`}</h2>
    <div className="rule-fields">
      <label>Име<Input value={input.name} maxLength={120} onChange={event => update({ name: event.target.value })} /></label>
      <label>Режим<select className="input select-input" value={input.mode} aria-describedby={`${hintId}-mode`}
        onChange={event => update({ mode: event.target.value as AutomationMode })}>
        <option value="simulate">Симулация</option>
        <option value="live" disabled={!live}>Изпълнение{live ? '' : ' (заключено)'}</option>
      </select></label>
      <p id={`${hintId}-mode`} className="muted wide">{live
        ? 'В режим „Изпълнение“ правилото изпраща команди към устройства, които разрешават автоматизация.'
        : 'Изпълнението е заключено, докато Owner не включи „Реално изпълнение“ в Settings на имота. Дотогава всяко правило само симулира.'}</p>
      <label className="wide">Описание<Input value={input.description ?? ''} maxLength={500}
        onChange={event => update({ description: event.target.value || null })} /></label>
      <label>Пауза между изпълненията (мин)<Input type="number" min={0} max={1440} value={input.cooldownMinutes}
        onChange={event => update({ cooldownMinutes: Math.max(0, Math.round(Number(event.target.value)) || 0) })} /></label>
      <label>Макс. изпълнения на час<Input type="number" min={1} max={60} value={input.maxRunsPerHour}
        onChange={event => update({ maxRunsPerHour: Math.max(1, Math.round(Number(event.target.value)) || 1) })} /></label>
      <label>Приоритет<Input type="number" min={-100} max={100} value={input.priority} aria-describedby={`${hintId}-priority`}
        onChange={event => update({ priority: Math.round(Number(event.target.value)) || 0 })} /></label>
      <p id={`${hintId}-priority`} className="muted wide">Ако няколко правила искат различни неща за едно устройство едновременно, печели по-високият
        приоритет; другите се пропускат като конфликт.</p>
      <label className="check"><input type="checkbox" checked={input.enabled} onChange={event => update({ enabled: event.target.checked })} />Включена</label>
      <label className="check wide"><input type="checkbox" checked={episode} onChange={event => update(event.target.checked
        ? { endTrigger: triggerFor('condition', overview.incidentFamilies), restoreStepSeconds: input.restoreStepSeconds ?? 45,
          notifications: input.notifications ?? { onStart: true, onEnd: true, onProblem: true } }
        : { endTrigger: null, steps: null, options: null, actions: input.actions.map(action => ({ ...action, check: null })) })} />
        Епизод с връщане: при „Край“ върни промените</label>
    </div>

    <h3>{episode ? 'Начало' : 'Тригер'}</h3>
    <TriggerEditor trigger={input.trigger} overview={overview} index={index} property={property} label={episode ? 'Начало' : 'Тригер'}
      onChange={trigger => update({ trigger })} />
    {episode && <>
      <h3>Край</h3>
      <p className="muted">Когато условието за край се задържи, епизодът свършва и промените се връщат по едно устройство, в обратен ред.</p>
      <TriggerEditor trigger={input.endTrigger!} overview={overview} index={index} property={property} label="Край" end
        onChange={endTrigger => update({ endTrigger })} />
      <div className="rule-fields">
        <label>Пауза между устройствата при връщане (сек)<Input type="number" min={5} max={600} value={input.restoreStepSeconds ?? 45}
          onChange={event => update({ restoreStepSeconds: Math.min(600, Math.max(5, Math.round(Number(event.target.value)) || 45)) })} /></label>
        <label>Текст за банера (край)<Input value={input.recoveryLabel ?? ''} maxLength={60} placeholder="например стабилна мрежа"
          onChange={event => update({ recoveryLabel: event.target.value || null })} /></label>
        <fieldset className="wide automation-days">
          <legend>Известия</legend>
          {([['onStart', 'При начало'], ['onEnd', 'При край (какво е върнато)'], ['onProblem', 'При проблем с връщането']] as const).map(([key, label]) =>
            <label key={key} className="check"><input type="checkbox" checked={input.notifications?.[key] ?? true}
              onChange={event => update({ notifications: { onStart: true, onEnd: true, onProblem: true, ...input.notifications, [key]: event.target.checked } })} />
              {label}</label>)}
        </fieldset>
      </div>
    </>}

    {episode && <OptionsEditor options={input.options ?? null} overview={overview} ruleId={ruleId}
      onChange={options => update({ options })} />}

    <h3>Действия</h3>
    <ActionsEditor actions={input.actions} devices={devices} episode={episode} label="Действие" hintId={`${hintId}-devices`} index={index}
      onChange={actions => update({ actions })} />

    {episode && <>
      <h3>Стъпки</h3>
      <p className="muted">Допълнителни действия със собствено условие, например „батерия под 50%“. Стъпката се изпълнява веднъж за епизод, а при
        край се връща като останалите.</p>
      {steps.map((step, at) => <div key={at} className="rule-group automation-step" role="group" aria-label={`Стъпка ${at + 1}`}>
        <div className="rule-fields">
          <label>Име на стъпката<Input value={step.name} maxLength={60} onChange={event => setStep(at, { ...step, name: event.target.value })} /></label>
          <label>Задържане (мин)<Input type="number" min={0} max={1440} step={0.5} value={step.holdSeconds / 60}
            onChange={event => setStep(at, { ...step, holdSeconds: minutes(event.target.value) })} /></label>
          <label className="check"><input type="checkbox" checked={step.enabled} onChange={event => setStep(at, { ...step, enabled: event.target.checked })} />
            Стъпката е включена</label>
        </div>
        <GroupEditor group={step.condition} depth={1} index={index} timeZone={property.timeZone} nextId={() => nextConditionId(step.condition)}
          onChange={condition => setStep(at, { ...step, condition })} />
        <ActionsEditor actions={step.actions} devices={devices} episode label={`Стъпка ${at + 1}, действие`} hintId={`${hintId}-devices`} index={index}
          onChange={actions => setStep(at, { ...step, actions })} />
        <Button variant="ghost" onClick={() => setStep(at, null)}>Премахни стъпката</Button>
      </div>)}
      <div className="filters">
        <Button variant="outline" disabled={steps.length >= maxSteps}
          onClick={() => update({ steps: [...steps, { name: `Стъпка ${steps.length + 1}`, enabled: false, condition: emptyGroup, holdSeconds: 120, actions: [] }] })}>
          Добави стъпка</Button>
      </div>
    </>}
    <p id={`${hintId}-devices`} className="muted">{devices.some(device => device.eligible && device.allowAutomation) ? ''
      : 'Още няма устройство, което разрешава автоматизация. '}
      Устройство се добавя, след като Owner избере „Разреши автоматизация“ в менюто „⋯“ на картата му (Daikin или eWeLink).
      Altherma, Smart Life / Tuya и Growatt са само за четене и не могат да бъдат цел.</p>

    {shownErrors.length > 0 && <ul className="form-error" role="alert">{shownErrors.map(error => <li key={error}>{error}</li>)}</ul>}
    {save.isError && <p className="form-error" role="alert">{save.error instanceof AutomationApiError ? save.error.message : 'Автоматизацията не беше запазена.'}</p>}
    <div className="filters">
      <Button onClick={submit} disabled={save.isPending}>{save.isPending ? 'Запазване…' : 'Запази'}</Button>
      <Button variant="ghost" onClick={onCancel}>Отказ</Button>
    </div>
  </Card>
}

const defaultOptions: EpisodeOptions = { window: null, yieldTo: [], minActiveMinutes: 0, effectBackoffMinutes: 60 }

/**
 * Episode settings: a local time window (or by the sun with the property's coordinates), the rules whose episodes take precedence, the minimum
 * episode time and the wait after a failed effect check.
 */
function OptionsEditor({ options, overview, ruleId, onChange }: {
  options: EpisodeOptions | null; overview: AutomationOverview; ruleId?: number; onChange: (options: EpisodeOptions | null) => void
}) {
  const current = options ?? defaultOptions
  const set = (patch: Partial<EpisodeOptions>) => onChange({ ...current, ...patch })
  const window = current.window
  const yields = current.yieldTo ?? []
  const toggleYield = (key: string, on: boolean) => set({ yieldTo: on ? [...yields, key] : yields.filter(item => item !== key) })
  const others = overview.rules.filter(rule => rule.endTrigger && rule.id !== ruleId)
  const coordinates = overview.settings.latitude != null && overview.settings.longitude != null
  return <div role="group" aria-label="Настройки на епизода">
    <h3>Ограничения на епизода</h3>
    <div className="rule-fields">
      <label className="check wide"><input type="checkbox" checked={!!window}
        onChange={event => set({ window: event.target.checked ? { from: '10:00', to: '16:00', sun: false, afterSunriseMinutes: 60, beforeSunsetMinutes: 60 } : null })} />
        Само в часов прозорец (започва вътре, свършва при излизане)</label>
      {window && <>
        <label>От (чч:мм)<Input value={window.from} maxLength={5} onChange={event => set({ window: { ...window, from: event.target.value } })} /></label>
        <label>До (чч:мм)<Input value={window.to} maxLength={5} onChange={event => set({ window: { ...window, to: event.target.value } })} /></label>
        <label className="check wide"><input type="checkbox" checked={window.sun} onChange={event => set({ window: { ...window, sun: event.target.checked } })} />
          По слънцето: от изгрев + до залез − (по координатите на имота)</label>
        {window.sun && <>
          <label>След изгрев (мин)<Input type="number" min={-180} max={360} value={window.afterSunriseMinutes}
            onChange={event => set({ window: { ...window, afterSunriseMinutes: Math.round(Number(event.target.value)) || 0 } })} /></label>
          <label>Преди залез (мин)<Input type="number" min={-180} max={360} value={window.beforeSunsetMinutes}
            onChange={event => set({ window: { ...window, beforeSunsetMinutes: Math.round(Number(event.target.value)) || 0 } })} /></label>
          <p className="muted wide">{coordinates ? 'Координатите на имота са зададени в Settings → Автоматизации.'
            : 'Имотът няма координати, затова се ползват часовете „От“ и „До“. Задай ги в Settings → Автоматизации.'}</p>
        </>}
      </>}
      <label>Минимум включен епизод (мин)<Input type="number" min={0} max={1440} value={current.minActiveMinutes}
        onChange={event => set({ minActiveMinutes: Math.max(0, Math.round(Number(event.target.value)) || 0) })} /></label>
      <label>Изчакване след неуспешна проверка (мин)<Input type="number" min={0} max={1440} value={current.effectBackoffMinutes}
        onChange={event => set({ effectBackoffMinutes: Math.max(0, Math.round(Number(event.target.value)) || 0) })} /></label>
      <fieldset className="wide automation-days">
        <legend>Отстъпва на (активен епизод на тези правила спира и блокира това)</legend>
        <label className="check"><input type="checkbox" checked={yields.includes(`template:${templateCodes.gridOutage}`)}
          onChange={event => toggleYield(`template:${templateCodes.gridOutage}`, event.target.checked)} />Всяко правило „Отпадане на мрежата“ от шаблона</label>
        {others.map(rule => <label key={rule.id} className="check"><input type="checkbox" checked={yields.includes(`rule:${rule.id}`)}
          onChange={event => toggleYield(`rule:${rule.id}`, event.target.checked)} />{rule.name}</label>)}
      </fieldset>
      <p className="muted wide">„Минимум включен“ и прозорецът се спазват при нормален край. Неуспешна проверка на ефекта и отстъпване спират епизода веднага.</p>
    </div>
  </div>
}

/** An action's effect check: when it runs, the device power it assumes, and how far each watched measurement may move. */
function EffectCheckEditor({ check, index, onChange }: {
  check: AutomationEffectCheck; index: SignalIndex; onChange: (check: AutomationEffectCheck | null) => void
}) {
  return <fieldset className="wide automation-effect">
    <legend>Проверка на ефекта</legend>
    <div className="rule-fields">
      <label>След (мин)<Input type="number" min={1} max={60} value={check.delaySeconds / 60}
        onChange={event => onChange({ ...check, delaySeconds: Math.min(3600, Math.max(60, minutes(event.target.value))) })} /></label>
      <label>Мощност на устройството, ако няма показания (W)<Input type="number" min={1} max={50000} value={check.fallbackPowerWatts}
        onChange={event => onChange({ ...check, fallbackPowerWatts: Math.max(1, Math.round(Number(event.target.value)) || 1) })} /></label>
    </div>
    <ul className="automation-watches">{check.watches.map((watch, at) => <li key={at}>
      <strong>{watch.label}</strong> <small className="muted">({watch.signals.map(signal => index.get(signal)?.label ?? 'липсващ сигнал').join(' + ')})</small>
      {' '}не бива да {watch.direction === 'rise' ? 'се вдигне' : 'спадне'} с повече от{' '}
      {watch.maxChangeFraction != null
        ? <label className="inline-field"><Input type="number" min={1} max={500} aria-label={`${watch.label}: % от мощността`}
          value={Math.round(watch.maxChangeFraction * 100)} onChange={event => onChange({ ...check, watches: check.watches.map((item, position) =>
            position === at ? { ...item, maxChangeFraction: Math.max(1, Number(event.target.value) || 1) / 100 } : item) })} /> % от мощността</label>
        : <>{watch.maxChange}</>}
    </li>)}</ul>
    <p className="muted">Ако условието не е изпълнено или няма нови данни, епизодът спира веднага, промените се връщат и правилото изчаква.</p>
    <Button variant="ghost" onClick={() => onChange(null)}>Махни проверката</Button>
  </fieldset>
}

/** A start or end trigger: a condition with hold and recovery, an alert incident, or a schedule. */
function TriggerEditor({ trigger, overview, index, property, label, end = false, onChange }: {
  trigger: AutomationTrigger; overview: AutomationOverview; index: SignalIndex; property: Property; label: string; end?: boolean
  onChange: (trigger: AutomationTrigger) => void
}) {
  const name = useId()
  const set = (patch: Partial<AutomationTrigger>) => onChange({ ...trigger, ...patch })
  return <div role="group" aria-label={label}>
    <fieldset className="automation-trigger-kind">
      <legend className="sr-only">Вид тригер ({label})</legend>
      {([['condition', 'Условие върху данни'], ['incident', 'Инцидент от аларма'], ['schedule', 'График']] as const).map(([kind, text]) =>
        <label key={kind} className="check"><input type="radio" name={name} checked={trigger.kind === kind}
          onChange={() => onChange(triggerFor(kind, overview.incidentFamilies))} />{text}</label>)}
    </fieldset>
    {trigger.kind === 'condition' && <>
      <GroupEditor group={trigger.condition ?? emptyGroup} depth={1} index={index} timeZone={property.timeZone}
        nextId={() => nextConditionId(trigger.condition ?? emptyGroup)} onChange={(condition: RuleGroup) => set({ condition })} />
      <div className="rule-fields">
        <label>Задържане (мин)<Input type="number" min={0} max={1440} step={0.5} value={(trigger.holdSeconds ?? 0) / 60}
          onChange={event => set({ holdSeconds: minutes(event.target.value) })} /></label>
        {!end && <label>Изчакване преди повторно задействане (мин)<Input type="number" min={0} max={1440} step={0.5}
          value={(trigger.recoverySeconds ?? 0) / 60} onChange={event => set({ recoverySeconds: minutes(event.target.value) })} /></label>}
        <p className="muted wide">{end
          ? 'Условието за край трябва да е изпълнено без прекъсване толкова минути, например „мрежата е налична 5 мин“.'
          : 'Условието трябва да е изпълнено поне толкова минути. После правилото не се задейства отново, докато условието не спре да е изпълнено за времето на изчакване. Хистерезисът на всяко условие задава отделен праг за това.'}
          {' '}При стари или липсващи данни нищо не започва и не свършва.</p>
      </div>
    </>}
    {trigger.kind === 'incident' && <div className="rule-fields">
      {overview.incidentFamilies.length === 0
        ? <p className="muted wide">В този имот няма аларми, които отварят инциденти. Създай аларма, например „Set up grid outage alerts“.</p>
        : <label>Инцидент<select className="input select-input" value={trigger.incidentFamily ?? ''}
          onChange={event => set({ incidentFamily: event.target.value })}>
          {overview.incidentFamilies.map(family => <option key={family.key} value={family.key}>{family.label} ({family.key})</option>)}
        </select></label>}
      <label>Кога<select className="input select-input" value={trigger.incidentEdge ?? 'opened'}
        onChange={event => set({ incidentEdge: event.target.value as 'opened' | 'resolved' })}>
        <option value="opened">Когато се отвори</option><option value="resolved">Когато се затвори</option>
      </select></label>
    </div>}
    {trigger.kind === 'schedule' && <div className="rule-fields">
      <label>Час (чч:мм)<Input value={trigger.schedule?.time ?? ''} placeholder="07:30" maxLength={5} inputMode="numeric"
        onChange={event => set({ schedule: { days: trigger.schedule?.days ?? [], time: event.target.value } })} /></label>
      <fieldset className="wide automation-days">
        <legend>Дни</legend>
        {weekdays.map(day => <label key={day.value} className="check"><input type="checkbox" checked={trigger.schedule?.days.includes(day.value) ?? false}
          onChange={event => {
            const days = trigger.schedule?.days ?? []
            set({ schedule: { time: trigger.schedule?.time ?? '07:00', days: event.target.checked ? [...days, day.value] : days.filter(item => item !== day.value) } })
          }} />{day.label}</label>)}
      </fieldset>
      <p className="muted wide">По местно време на имота ({property.timeZone}). При смяна на часа несъществуващият час се изпълнява веднага след
        прехода, а повтарящият се час – само веднъж.</p>
    </div>}
  </div>
}

/** Action rows: device, operation, value and, in an episode, what happens to the change when it ends. */
function ActionsEditor({ actions, devices, episode, label, hintId, index, onChange }: {
  actions: AutomationAction[]; devices: AutomationTarget[]; episode: boolean; label: string; hintId: string; index: SignalIndex
  onChange: (actions: AutomationAction[]) => void
}) {
  const eligible = devices.filter(device => device.eligible)
  const usable = eligible.filter(device => device.allowAutomation)
  const set = (at: number, action: AutomationAction | null) =>
    onChange(action ? actions.map((item, position) => position === at ? action : item) : actions.filter((_, position) => position !== at))
  return <>
    {actions.map((action, at) => {
      const device = devices.find(item => item.deviceId === action.deviceId)
      const capability = device?.capabilities.find(item => item.operation === action.operation)
      const restore = action.restore ?? 'restorePrevious'
      const valueField = (text: string, value: string, change: (value: string) => void) => action.operation === 'power'
        ? <label>{text}<select className="input select-input" value={value} onChange={event => change(event.target.value)}>
          <option value="on">Включи</option><option value="off">Изключи</option></select></label>
        : capability?.values.length && !capability.range && !action.relative
          ? <label>{text}<select className="input select-input" value={value} onChange={event => change(event.target.value)}>
            {capability.values.map(item => <option key={item} value={item}>{item}</option>)}</select></label>
          : <label>{text}{action.relative ? ' (°C спрямо преди)' : capability?.range
            ? ` (${capability.range.min}–${capability.range.max}${capability.values.length ? ` или ${capability.values.join(', ')}` : ''})` : ''}
            <Input value={value} maxLength={32} onChange={event => change(event.target.value.trim())} /></label>
      return <div key={at} className="rule-condition automation-action" role="group" aria-label={`${label} ${at + 1}`}>
        <label>Устройство<select className="input select-input" value={action.deviceId} aria-describedby={hintId}
          onChange={event => {
            const next = devices.find(item => item.deviceId === Number(event.target.value))
            const operation = next?.capabilities[0]?.operation ?? 'power'
            set(at, { deviceId: Number(event.target.value), operation, value: defaultValue(next, operation), restore })
          }}>
          {eligible.map(item => <option key={item.deviceId} value={item.deviceId} disabled={!item.allowAutomation && item.deviceId !== action.deviceId}>
            {deviceLabel(item)}{item.allowAutomation ? '' : ' — автоматизацията не е разрешена'}</option>)}
        </select></label>
        <label>Операция<select className="input select-input" value={action.operation}
          onChange={event => {
            const operation = event.target.value as Operation
            set(at, { ...action, operation, value: defaultValue(device, operation), relative: false, restoreValue: null })
          }}>
          {(device?.capabilities ?? [{ operation: action.operation }]).map(item =>
            <option key={item.operation} value={item.operation}>{operationLabels[item.operation]}</option>)}
        </select></label>
        {valueField('Стойност', action.value, value => set(at, { ...action, value }))}
        {action.operation === 'target' && <label className="check"><input type="checkbox" checked={!!action.relative}
          onChange={event => set(at, { ...action, relative: event.target.checked, value: event.target.checked ? '-2' : defaultValue(device, 'target') })} />
          Относително към целта преди епизода</label>}
        {episode && <label>При възстановяване<select className="input select-input" value={restore}
          onChange={event => {
            const next = event.target.value as RestoreMode
            set(at, { ...action, restore: next, restoreValue: next === 'setSpecific' ? action.restoreValue ?? (action.operation === 'power' ? 'on' : '') : null })
          }}>
          {(Object.keys(restoreLabels) as RestoreMode[]).map(mode => <option key={mode} value={mode}>{restoreLabels[mode]}</option>)}
        </select></label>}
        {episode && restore === 'setSpecific' && (action.operation === 'power'
          ? <label>Стойност при връщане<select className="input select-input" value={action.restoreValue ?? 'on'}
            onChange={event => set(at, { ...action, restoreValue: event.target.value })}>
            <option value="on">Включи</option><option value="off">Изключи</option></select></label>
          : <label>Стойност при връщане<Input value={action.restoreValue ?? ''} maxLength={32}
            onChange={event => set(at, { ...action, restoreValue: event.target.value.trim() || null })} /></label>)}
        {episode && action.check && <EffectCheckEditor check={action.check} index={index}
          onChange={check => set(at, { ...action, check })} />}
        {device && !device.allowAutomation && <p className="automation-warning wide">{deviceLabel(device)} не разрешава автоматизация; действието ще се пропуска.</p>}
        <Button variant="ghost" onClick={() => set(at, null)}>Премахни действието</Button>
      </div>
    })}
    <div className="filters">
      <Button variant="outline" disabled={usable.length === 0 || actions.length >= maxActions}
        onClick={() => {
          const device = usable[0]!
          const operation = device.capabilities[0]?.operation ?? 'power'
          onChange([...actions, { deviceId: device.deviceId, operation, value: defaultValue(device, operation), restore: 'restorePrevious' }])
        }}>Добави действие</Button>
    </div>
  </>
}
