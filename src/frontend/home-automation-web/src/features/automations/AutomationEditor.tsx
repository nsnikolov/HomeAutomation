import { useId, useMemo, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import { conditions, signalIndex, type RuleGroup, type SignalCatalogEntry } from '../../shared/alerts'
import {
  AutomationApiError, automationsApi, operationLabels, weekdays, type AutomationAction, type AutomationMode, type AutomationOverview,
  type AutomationRuleInput, type AutomationTarget, type AutomationTriggerKind, type Operation,
} from '../../shared/automations'
import type { Property } from '../../shared/types'
import { Button, Card, Input } from '../../shared/ui'
import { GroupEditor } from '../alerts/RuleEditor'

export function emptyAutomation(): AutomationRuleInput {
  return {
    name: '', description: null, enabled: false, mode: 'simulate',
    trigger: { kind: 'condition', condition: { operator: 'and', children: [] }, holdSeconds: 300, recoverySeconds: 300 },
    actions: [], cooldownMinutes: 30, maxRunsPerHour: 4, priority: 0,
  }
}

const minutes = (value: string) => Math.max(0, Math.round(Number(value) * 60) || 0)
const timePattern = /^([01]\d|2[0-3]):[0-5]\d$/

/** Problems the editor explains before asking the server, which validates everything again. */
export function validateAutomation(input: AutomationRuleInput): string[] {
  const errors: string[] = []
  if (!input.name.trim()) errors.push('Дай име на автоматизацията.')
  const trigger = input.trigger
  if (trigger.kind === 'condition' && conditions(trigger.condition ?? { operator: 'and', children: [] }).length === 0)
    errors.push('Добави поне едно условие.')
  if (trigger.kind === 'incident' && !trigger.incidentFamily) errors.push('Избери инцидента, който стартира правилото.')
  if (trigger.kind === 'schedule' && !timePattern.test(trigger.schedule?.time ?? '')) errors.push('Въведи час във формат чч:мм, например 07:30.')
  if (trigger.kind === 'schedule' && !(trigger.schedule?.days.length)) errors.push('Избери поне един ден.')
  if (input.actions.length === 0) errors.push('Добави поне едно действие.')
  if (input.actions.some(action => !action.value)) errors.push('Всяко действие има нужда от стойност.')
  return errors
}

function triggerFor(kind: AutomationTriggerKind, families: AutomationOverview['incidentFamilies']): AutomationRuleInput['trigger'] {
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

type Props = {
  property: Property; overview: AutomationOverview; devices: AutomationTarget[]; catalog: SignalCatalogEntry[]; initial: AutomationRuleInput
  ruleId?: number; revision?: number; onSaved: (message: string) => void; onCancel: () => void
}

export function AutomationEditor({ property, overview, devices, catalog, initial, ruleId, revision, onSaved, onCancel }: Props) {
  const hintId = useId()
  const [input, setInput] = useState<AutomationRuleInput>(initial)
  const [shownErrors, setShownErrors] = useState<string[]>([])
  const index = useMemo(() => signalIndex(catalog), [catalog])
  const eligible = devices.filter(device => device.eligible)
  const usable = eligible.filter(device => device.allowAutomation)
  const live = overview.settings.live
  const save = useMutation({
    mutationFn: async () => {
      if (ruleId === undefined) await automationsApi.create(property.id, input)
      else await automationsApi.update(property.id, ruleId, { ...input, expectedRevision: revision })
    },
    onSuccess: () => onSaved(ruleId === undefined ? `„${input.name.trim()}“ е създадена.` : `„${input.name.trim()}“ е запазена.`),
  })
  const update = (patch: Partial<AutomationRuleInput>) => setInput(current => ({ ...current, ...patch }))
  const trigger = input.trigger
  const setTrigger = (patch: Partial<AutomationRuleInput['trigger']>) => update({ trigger: { ...trigger, ...patch } })
  const nextId = () => {
    const used = new Set(conditions(trigger.condition ?? { operator: 'and', children: [] }).map(condition => condition.id))
    let next = 1
    while (used.has(`c${next}`)) next++
    return `c${next}`
  }
  const setAction = (at: number, action: AutomationAction | null) => update({
    actions: action ? input.actions.map((item, position) => position === at ? action : item) : input.actions.filter((_, position) => position !== at),
  })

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
    </div>

    <h3>Тригер</h3>
    <fieldset className="automation-trigger-kind">
      <legend className="sr-only">Вид тригер</legend>
      {([['condition', 'Условие върху данни'], ['incident', 'Инцидент от аларма'], ['schedule', 'График']] as const).map(([kind, label]) =>
        <label key={kind} className="check"><input type="radio" name={`${hintId}-trigger`} checked={trigger.kind === kind}
          onChange={() => update({ trigger: triggerFor(kind, overview.incidentFamilies) })} />{label}</label>)}
    </fieldset>
    {trigger.kind === 'condition' && <>
      <GroupEditor group={trigger.condition ?? { operator: 'and', children: [] }} depth={1} index={index} timeZone={property.timeZone}
        nextId={nextId} onChange={(condition: RuleGroup) => setTrigger({ condition })} />
      <div className="rule-fields">
        <label>Задържане (мин)<Input type="number" min={0} max={1440} step={0.5} value={(trigger.holdSeconds ?? 0) / 60}
          onChange={event => setTrigger({ holdSeconds: minutes(event.target.value) })} /></label>
        <label>Изчакване преди повторно задействане (мин)<Input type="number" min={0} max={1440} step={0.5} value={(trigger.recoverySeconds ?? 0) / 60}
          onChange={event => setTrigger({ recoverySeconds: minutes(event.target.value) })} /></label>
        <p className="muted wide">Условието трябва да е изпълнено поне толкова минути. После правилото не се задейства отново, докато условието
          не спре да е изпълнено за времето на изчакване. Хистерезисът на всяко условие задава отделен праг за това.
          При стари или липсващи данни правилото не прави нищо.</p>
      </div>
    </>}
    {trigger.kind === 'incident' && <div className="rule-fields">
      {overview.incidentFamilies.length === 0
        ? <p className="muted wide">В този имот няма аларми, които отварят инциденти. Създай аларма, например „Set up grid outage alerts“.</p>
        : <label>Инцидент<select className="input select-input" value={trigger.incidentFamily ?? ''}
          onChange={event => setTrigger({ incidentFamily: event.target.value })}>
          {overview.incidentFamilies.map(family => <option key={family.key} value={family.key}>{family.label} ({family.key})</option>)}
        </select></label>}
      <label>Кога<select className="input select-input" value={trigger.incidentEdge ?? 'opened'}
        onChange={event => setTrigger({ incidentEdge: event.target.value as 'opened' | 'resolved' })}>
        <option value="opened">Когато се отвори</option><option value="resolved">Когато се затвори</option>
      </select></label>
    </div>}
    {trigger.kind === 'schedule' && <div className="rule-fields">
      <label>Час (чч:мм)<Input value={trigger.schedule?.time ?? ''} placeholder="07:30" maxLength={5} inputMode="numeric"
        onChange={event => setTrigger({ schedule: { days: trigger.schedule?.days ?? [], time: event.target.value } })} /></label>
      <fieldset className="wide automation-days">
        <legend>Дни</legend>
        {weekdays.map(day => <label key={day.value} className="check"><input type="checkbox" checked={trigger.schedule?.days.includes(day.value) ?? false}
          onChange={event => {
            const days = trigger.schedule?.days ?? []
            setTrigger({ schedule: { time: trigger.schedule?.time ?? '07:00',
              days: event.target.checked ? [...days, day.value] : days.filter(item => item !== day.value) } })
          }} />{day.label}</label>)}
      </fieldset>
      <p className="muted wide">По местно време на имота ({property.timeZone}). При смяна на часа несъществуващият час се изпълнява веднага след
        прехода, а повтарящият се час – само веднъж.</p>
    </div>}

    <h3>Действия</h3>
    {input.actions.map((action, at) => {
      const device = devices.find(item => item.deviceId === action.deviceId)
      const capability = device?.capabilities.find(item => item.operation === action.operation)
      return <div key={at} className="rule-condition automation-action" role="group" aria-label={`Действие ${at + 1}`}>
        <label>Устройство<select className="input select-input" value={action.deviceId} aria-describedby={`${hintId}-devices`}
          onChange={event => {
            const next = devices.find(item => item.deviceId === Number(event.target.value))
            const operation = next?.capabilities[0]?.operation ?? 'power'
            setAction(at, { deviceId: Number(event.target.value), operation, value: defaultValue(next, operation) })
          }}>
          {eligible.map(item => <option key={item.deviceId} value={item.deviceId} disabled={!item.allowAutomation && item.deviceId !== action.deviceId}>
            {item.name}{item.allowAutomation ? '' : ' — автоматизацията не е разрешена'}</option>)}
        </select></label>
        <label>Операция<select className="input select-input" value={action.operation}
          onChange={event => {
            const operation = event.target.value as Operation
            setAction(at, { ...action, operation, value: defaultValue(device, operation) })
          }}>
          {(device?.capabilities ?? [{ operation: action.operation }]).map(item =>
            <option key={item.operation} value={item.operation}>{operationLabels[item.operation]}</option>)}
        </select></label>
        {action.operation === 'power'
          ? <label>Стойност<select className="input select-input" value={action.value} onChange={event => setAction(at, { ...action, value: event.target.value })}>
            <option value="on">Включи</option><option value="off">Изключи</option></select></label>
          : capability?.values.length && !capability.range
            ? <label>Стойност<select className="input select-input" value={action.value} onChange={event => setAction(at, { ...action, value: event.target.value })}>
              {capability.values.map(value => <option key={value} value={value}>{value}</option>)}</select></label>
            : <label>Стойност{capability?.range ? ` (${capability.range.min}–${capability.range.max}${capability.values.length ? ` или ${capability.values.join(', ')}` : ''})` : ''}
              <Input value={action.value} maxLength={32} onChange={event => setAction(at, { ...action, value: event.target.value.trim() })} /></label>}
        {device && !device.allowAutomation && <p className="automation-warning wide">{device.name} не разрешава автоматизация; действието ще се пропуска.</p>}
        <Button variant="ghost" onClick={() => setAction(at, null)}>Премахни действието</Button>
      </div>
    })}
    <div className="filters">
      <Button variant="outline" disabled={usable.length === 0 || input.actions.length >= 6}
        onClick={() => {
          const device = usable[0]!
          const operation = device.capabilities[0]?.operation ?? 'power'
          update({ actions: [...input.actions, { deviceId: device.deviceId, operation, value: defaultValue(device, operation) }] })
        }}>Добави действие</Button>
    </div>
    <p id={`${hintId}-devices`} className="muted">{usable.length === 0 ? 'Още няма устройство, което разрешава автоматизация. ' : ''}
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
