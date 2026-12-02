import { useId, useMemo, useState } from 'react'
import { useMutation } from '@tanstack/react-query'
import {
  aggregationLabel, AlertApiError, alertsApi, conditions, defaultPolicy, evidenceValue, operatorLabel, qualityLabel, ruleSummary, severityLabel,
  signalIndex, signalKey, type AlertRuleInput, type AlertRulePreview, type ConditionOperator, type RuleCondition, type RuleGroup, type Severity,
  type SignalCatalogEntry, type SignalIndex,
} from '../../shared/alerts'
import type { Property } from '../../shared/types'
import { Button, Card, Input } from '../../shared/ui'
import { formatDateTime } from '../../shared/dates'
import { TruthBadge } from './AlertBits'

const maxDepth = 3
const maxConditions = 12

export function emptyRule(): AlertRuleInput {
  return {
    name: '', description: null, enabled: true, severity: 'warning', correlationKey: null, incidentTitle: null,
    definition: { operator: 'and', children: [] }, activationSeconds: 60, recoverySeconds: 120, notifications: { ...defaultPolicy },
  }
}

const minutesToSeconds = (value: string) => Math.max(0, Math.round(Number(value) * 60) || 0)

/**
 * Hysteresis is entered as a margin X and stored as the existing recovery threshold: threshold − X for “above”, threshold + X
 * for “below”. An empty or zero margin clears it (the rule closes on the threshold itself).
 */
export function recoveryFor(operator: ConditionOperator, threshold: number | null | undefined, margin: string) {
  const value = Number(margin)
  if (margin === '' || !Number.isFinite(value) || value <= 0 || threshold == null) return null
  return operator.startsWith('greater') ? threshold - value : threshold + value
}

export function hysteresisText(operator: ConditionOperator, threshold: number, recovery: number | null | undefined, unit: string | null | undefined) {
  const above = operator.startsWith('greater')
  const opens = `${above ? (operator === 'greaterThan' ? '>' : '≥') : (operator === 'lessThan' ? '<' : '≤')} ${threshold}${unit ? ` ${unit}` : ''}`
  const closes = `${above ? '<' : '>'} ${recovery ?? threshold}${unit ? ` ${unit}` : ''}`
  return `Отваря при ${opens}, затваря при ${closes}.`
}

/** Problems the editor can explain before asking the server, which validates everything again. */
export function validateRule(input: AlertRuleInput): string[] {
  const errors: string[] = []
  if (!input.name.trim()) errors.push('Give the rule a name.')
  const all = conditions(input.definition)
  if (all.length === 0) errors.push('Add at least one condition.')
  if (all.length > maxConditions) errors.push(`A rule can have at most ${maxConditions} conditions.`)
  all.forEach((condition, index) => {
    const label = `Condition ${index + 1}`
    if (condition.signals.length === 0) errors.push(`${label}: choose a signal.`)
    const numeric = ['lessThan', 'lessThanOrEqual', 'greaterThan', 'greaterThanOrEqual', 'equals', 'notEquals'].includes(condition.operator) &&
      condition.text == null
    if (numeric && condition.signals[0]?.kind === 'measurement' && (condition.number == null || !Number.isFinite(condition.number)))
      errors.push(`${label}: enter a threshold.`)
    if (condition.recoveryNumber != null && condition.number != null && (
      (condition.operator.startsWith('less') && condition.recoveryNumber < condition.number) ||
      (condition.operator.startsWith('greater') && condition.recoveryNumber > condition.number)))
      errors.push(`${label}: the recovery threshold must be on the recovered side of the activation threshold.`)
    if ((condition.operator === 'eventOccurred' || condition.operator === 'stateChanged') && !condition.windowSeconds)
      errors.push(`${label}: choose how far back to look.`)
  })
  if (input.correlationKey && !/^[a-z][a-z0-9._:-]{0,79}$/.test(input.correlationKey))
    errors.push('Use a correlation group such as grid.outage: lower-case letters, digits, dots, dashes and colons.')
  return errors
}

type Props = {
  property: Property; catalog: SignalCatalogEntry[]; initial: AlertRuleInput; ruleId?: number; revision?: number
  onSaved: (message: string) => void; onCancel: () => void
}

export function RuleEditor({ property, catalog, initial, ruleId, revision, onSaved, onCancel }: Props) {
  const [input, setInput] = useState<AlertRuleInput>(() => ({ ...initial, notifications: initial.notifications ?? { ...defaultPolicy } }))
  const [shownErrors, setShownErrors] = useState<string[]>([])
  const [preview, setPreview] = useState<AlertRulePreview | null>(null)
  const index = useMemo(() => signalIndex(catalog), [catalog])
  // The slowest sampling interval among the rule's signals: a shorter hold cannot outlast one reading.
  const slowest = Math.max(0, ...conditions(input.definition).flatMap(condition => condition.signals)
    .map(signal => index.get(signal)?.samplingSeconds ?? 0))
  const labels = index.labels
  const errors = validateRule(input)
  const policy = input.notifications ?? defaultPolicy
  const save = useMutation({
    mutationFn: () => ruleId === undefined ? alertsApi.createRule(property.id, input)
      : alertsApi.updateRule(property.id, ruleId, { ...input, expectedRevision: revision }),
    onSuccess: () => onSaved(ruleId === undefined ? `Rule “${input.name.trim()}” created.` : `Rule “${input.name.trim()}” saved.`),
  })
  const evaluate = useMutation({ mutationFn: () => alertsApi.preview(property.id, input), onSuccess: setPreview })
  const update = (patch: Partial<AlertRuleInput>) => { setInput(current => ({ ...current, ...patch })); setPreview(null) }
  const nextId = () => {
    const used = new Set(conditions(input.definition).map(condition => condition.id))
    let index = 1
    while (used.has(`c${index}`)) index++
    return `c${index}`
  }

  function submit() {
    if (errors.length) { setShownErrors(errors); return }
    setShownErrors([])
    save.mutate()
  }

  return <Card className="rule-editor">
    <h2>{ruleId === undefined ? 'New alert rule' : `Edit ${initial.name}`}</h2>
    <p className="muted">Alert rules create incidents and notifications. They never switch or control equipment.</p>
    <div className="rule-fields">
      <label>Name<Input value={input.name} maxLength={120} onChange={event => update({ name: event.target.value })} /></label>
      <label>Severity<select className="input select-input" value={input.severity}
        onChange={event => update({ severity: event.target.value as Severity })}>
        {(['info', 'warning', 'critical'] as const).map(value => <option key={value} value={value}>{severityLabel[value]}</option>)}
      </select></label>
      <label className="wide">Description<Input value={input.description ?? ''} maxLength={500}
        onChange={event => update({ description: event.target.value || null })} /></label>
      <label>Correlation group<Input value={input.correlationKey ?? ''} placeholder="for example grid.outage" maxLength={80}
        aria-describedby="correlation-help" onChange={event => update({ correlationKey: event.target.value.trim().toLowerCase() || null })} /></label>
      <label>Incident title<Input value={input.incidentTitle ?? ''} placeholder="for example Grid power unavailable" maxLength={120}
        onChange={event => update({ incidentTitle: event.target.value || null })} /></label>
      <p id="correlation-help" className="muted wide">Rules with the same correlation group share one incident, which takes the highest active severity.
        Leave it empty for an independent incident.</p>
      <label>Задържане (мин)<Input type="number" min={0} max={1440} step={0.5} value={input.activationSeconds / 60}
        aria-describedby="hold-help" onChange={event => update({ activationSeconds: minutesToSeconds(event.target.value) })} /></label>
      <label>Изчакване преди затваряне (мин)<Input type="number" min={0} max={1440} step={0.5} value={input.recoverySeconds / 60}
        onChange={event => update({ recoverySeconds: minutesToSeconds(event.target.value) })} /></label>
      <p id="hold-help" className="muted wide">Задържане: условието трябва да е изпълнено поне толкова минути, преди да се отвори инцидент.
        Изчакване: колко минути условието трябва да не е изпълнено, преди инцидентът да се затвори.
        Хистерезисът при всяко условие задава отделен праг за затваряне.</p>
      {slowest > 0 && input.activationSeconds < slowest && <p className="muted wide rule-warning" role="note">
        Данните за тези сигнали идват на около {Math.round(slowest / 60)} мин. Задържане под {Math.round(slowest / 60)} мин не
        предпазва от трептене около прага; увеличи задържането или добави хистерезис.</p>}
      <label className="check"><input type="checkbox" checked={input.enabled} onChange={event => update({ enabled: event.target.checked })} />Enabled</label>
    </div>

    <h3>Conditions</h3>
    <GroupEditor group={input.definition} depth={1} index={index} timeZone={property.timeZone} nextId={nextId}
      onChange={definition => update({ definition })} />

    <h3>Notifications</h3>
    <fieldset className="rule-policy">
      <legend className="sr-only">Which changes notify</legend>
      {([['onActivation', 'When the incident opens'], ['onEscalation', 'When it escalates'], ['onDeescalation', 'When it de-escalates'],
        ['onResolution', 'When it recovers']] as const).map(([key, label]) =>
        <label key={key} className="check"><input type="checkbox" checked={policy[key]}
          onChange={event => update({ notifications: { ...policy, [key]: event.target.checked } })} />{label}</label>)}
      <label>Remind every (minutes, 0 = never)<Input type="number" min={0} max={1440} value={policy.reminderMinutes}
        onChange={event => update({ notifications: { ...policy, reminderMinutes: Number(event.target.value) } })} /></label>
      <label>Do not notify while this group is active<Input value={policy.suppressWhileActive ?? ''} placeholder="optional, for example grid.outage"
        onChange={event => update({ notifications: { ...policy, suppressWhileActive: event.target.value.trim().toLowerCase() || null } })} /></label>
    </fieldset>

    <p className="rule-summary" aria-live="polite">{conditions(input.definition).length > 0 ? ruleSummary(input, labels) : 'Add a condition to see a summary.'}</p>
    {shownErrors.length > 0 && <ul className="form-error" role="alert">{shownErrors.map(error => <li key={error}>{error}</li>)}</ul>}
    {save.isError && <p className="form-error" role="alert">{save.error instanceof AlertApiError ? save.error.message : 'The rule could not be saved.'}</p>}
    <div className="filters">
      <Button onClick={submit} disabled={save.isPending}>{save.isPending ? 'Saving…' : 'Save rule'}</Button>
      <Button variant="outline" onClick={() => evaluate.mutate()} disabled={evaluate.isPending || errors.length > 0}>
        {evaluate.isPending ? 'Checking…' : 'Preview with latest readings'}</Button>
      <Button variant="ghost" onClick={onCancel}>Cancel</Button>
    </div>
    {evaluate.isError && <p className="form-error" role="alert">The preview is unavailable.</p>}
    {preview && <RulePreview preview={preview} property={property} labels={labels} />}
  </Card>
}

export function GroupEditor({ group, depth, index, timeZone, nextId, onChange, onRemove }: {
  group: RuleGroup; depth: number; index: SignalIndex; timeZone: string; nextId: () => string; onChange: (group: RuleGroup) => void
  onRemove?: () => void
}) {
  const setChild = (at: number, node: RuleGroup['children'][number] | null) =>
    onChange({ ...group, children: node ? group.children.map((child, position) => position === at ? node : child) : group.children.filter((_, position) => position !== at) })
  const first = index.entries[0]
  return <div className={`rule-group depth-${depth}`} role="group" aria-label={depth === 1 ? 'Rule conditions' : 'Condition group'}>
    <div className="filters">
      <label>Match<select className="input select-input" value={group.operator}
        onChange={event => onChange({ ...group, operator: event.target.value as 'and' | 'or' })}>
        <option value="and">All of these (AND)</option><option value="or">Any of these (OR)</option>
      </select></label>
      {onRemove && <Button variant="ghost" onClick={onRemove}>Remove group</Button>}
    </div>
    {group.children.map((child, at) => <div key={child.condition?.id ?? `group-${at}`} className="rule-node">
      {at > 0 && <span className="rule-joiner">{group.operator.toUpperCase()}</span>}
      {child.condition
        ? <ConditionEditor condition={child.condition} index={index} timeZone={timeZone} onChange={condition => setChild(at, { condition })}
          onRemove={() => setChild(at, null)} />
        : child.group && <GroupEditor group={child.group} depth={depth + 1} index={index} timeZone={timeZone} nextId={nextId}
          onChange={nested => setChild(at, { group: nested })} onRemove={() => setChild(at, null)} />}
    </div>)}
    <div className="filters">
      <Button variant="outline" disabled={!first || group.children.length >= 8}
        onClick={() => onChange({ ...group, children: [...group.children, { condition: conditionFor(first!, nextId()) }] })}>Add condition</Button>
      {depth < maxDepth && <Button variant="ghost" disabled={!first || group.children.length >= 8}
        onClick={() => onChange({ ...group, children: [...group.children, {
          group: { operator: group.operator === 'and' ? 'or' : 'and', children: [{ condition: conditionFor(first!, nextId()) }] },
        }] })}>Add group</Button>}
    </div>
    {!first && <p className="muted">This property has no signals yet. Rules can use devices once they report data.</p>}
  </div>
}

/** A new condition for a signal, with the first operator its type supports and the suggested maximum reading age. */
export function conditionFor(entry: SignalCatalogEntry, id: string): RuleCondition {
  const operator = entry.operators[0]
  return {
    id, signals: [entry.signal], aggregation: 'single', operator, unit: entry.unit,
    number: entry.valueType === 'number' ? 0 : null,
    text: entry.valueType === 'status' && (operator === 'equals' || operator === 'notEquals') ? entry.states[0] ?? entry.text ?? '' : null,
    recoveryNumber: null, freshnessSeconds: entry.suggestedFreshnessSeconds,
    windowSeconds: operator === 'eventOccurred' || operator === 'stateChanged' ? 900 : null,
  }
}

/** The catalog's latest value for a signal; a missing reading is not the same as an unavailable signal. */
function latestReading(entry: SignalCatalogEntry, timeZone: string) {
  if (entry.valueType === 'event') return null
  if (!entry.observedAt) return 'No reading yet. Until one arrives this condition is unknown, never true.'
  const value = entry.number != null ? `${entry.number}${entry.unit ? entry.unit === '%' ? '%' : ` ${entry.unit}` : ''}`
    : entry.flag != null ? entry.flag ? 'On' : 'Off' : entry.text ?? 'No value'
  return `Latest reading ${value}, observed ${formatDateTime(entry.observedAt, timeZone)}.`
}

const numericOperators: ConditionOperator[] = ['lessThan', 'lessThanOrEqual', 'greaterThan', 'greaterThanOrEqual', 'equals', 'notEquals']

function ConditionEditor({ condition, index, timeZone, onChange, onRemove }: {
  condition: RuleCondition; index: SignalIndex; timeZone: string; onChange: (condition: RuleCondition) => void; onRemove: () => void
}) {
  const noteId = useId()
  const stored = condition.signals[0]
  const primary = index.get(stored)
  // A stored signal the property no longer offers stays as it is: it is shown as unavailable and never replaced by another one.
  const unavailable = !!stored && !primary
  const compatible = primary ? index.entries.filter(entry => entry !== primary && entry.signal.kind === primary.signal.kind &&
    entry.signal.metric === primary.signal.metric && entry.signal.eventCode === primary.signal.eventCode) : []
  const selected = new Set(condition.signals.map(signalKey))
  const operator = condition.operator
  const numeric = primary ? primary.valueType === 'number'
    : stored?.kind === 'measurement' && condition.text == null && numericOperators.includes(operator)
  const status = primary?.valueType === 'status' && (operator === 'equals' || operator === 'notEquals')
  const windowed = operator === 'eventOccurred' || operator === 'stateChanged'
  const ordered = operator.startsWith('less') || operator.startsWith('greater')
  const reading = primary ? latestReading(primary, timeZone) : null

  function choose(key: string) {
    const entry = index.byKey(key)
    if (entry) onChange(conditionFor(entry, condition.id))
  }
  function toggleExtra(entry: SignalCatalogEntry, on: boolean) {
    const key = signalKey(entry.signal)
    const signals = on ? [...condition.signals, entry.signal] : condition.signals.filter(signal => signalKey(signal) !== key)
    onChange({ ...condition, signals, aggregation: signals.length > 1 ? (condition.aggregation === 'single' ? 'all' : condition.aggregation) : 'single' })
  }
  function setOperator(value: ConditionOperator) {
    onChange({
      ...condition, operator: value, recoveryNumber: value.startsWith('less') || value.startsWith('greater') ? condition.recoveryNumber : null,
      windowSeconds: value === 'eventOccurred' || value === 'stateChanged' ? condition.windowSeconds ?? 900 : null,
      text: primary?.valueType === 'status' && (value === 'equals' || value === 'notEquals') ? condition.text ?? primary.states[0] ?? '' : null,
    })
  }

  return <div className="rule-condition" role="group" aria-label={`Condition ${condition.id}`}>
    <label className="wide">Signal<select className="input select-input" value={primary ? signalKey(primary.signal) : ''}
      aria-invalid={unavailable || undefined} aria-describedby={unavailable || reading ? noteId : undefined}
      onChange={event => choose(event.target.value)}>
      {!primary && <option value="" disabled>{unavailable ? 'Unavailable signal (choose another)' : 'Choose a signal'}</option>}
      {index.entries.map(entry => <option key={signalKey(entry.signal)} value={signalKey(entry.signal)}>{entry.label}</option>)}
    </select></label>
    {unavailable && <p id={noteId} className="form-error wide">This condition uses a signal this property no longer offers: its device may have
      moved, been removed or stopped reporting this measurement. The rule keeps that signal until you choose another one, and the condition
      stays unknown meanwhile.</p>}
    {reading && <p id={noteId} className="muted wide">{reading}</p>}
    {compatible.length > 0 && <fieldset className="wide rule-extra">
      <legend>Also check</legend>
      {compatible.map(entry => <label key={signalKey(entry.signal)} className="check"><input type="checkbox" checked={selected.has(signalKey(entry.signal))}
        onChange={event => toggleExtra(entry, event.target.checked)} />{entry.label}</label>)}
      {condition.signals.length > 1 && <label>Combine<select className="input select-input" value={condition.aggregation}
        onChange={event => onChange({ ...condition, aggregation: event.target.value as 'any' | 'all' | 'sum' })}>
        <option value="all">True when {aggregationLabel.all} matches</option>
        <option value="any">True when {aggregationLabel.any} matches</option>
        {numeric && primary?.signal.kind === 'measurement' && <option value="sum">Compare {aggregationLabel.sum}</option>}
      </select></label>}
    </fieldset>}
    <label>Comparison<select className="input select-input" value={operator} onChange={event => setOperator(event.target.value as ConditionOperator)}>
      {(primary?.operators ?? [operator]).map(value => <option key={value} value={value}>{operatorLabel[value]}</option>)}
    </select></label>
    {numeric && !windowed && <label>Threshold{condition.unit ? ` (${condition.unit})` : ''}<Input type="number" step="any"
      value={condition.number ?? ''} onChange={event => {
        const number = event.target.value === '' ? null : Number(event.target.value)
        // Keep the hysteresis margin when the threshold moves.
        const margin = condition.recoveryNumber != null && condition.number != null ? String(Math.abs(condition.recoveryNumber - condition.number)) : ''
        onChange({ ...condition, number, recoveryNumber: recoveryFor(operator, number, margin) })
      }} /></label>}
    {numeric && ordered && <label>Хистерезис{condition.unit ? ` (${condition.unit})` : ''}
      <Input type="number" step="any" min={0} placeholder="0" aria-describedby={`${noteId}-hysteresis`}
        value={condition.recoveryNumber != null && condition.number != null ? Math.abs(condition.recoveryNumber - condition.number) : ''}
        onChange={event => onChange({ ...condition, recoveryNumber: recoveryFor(operator, condition.number, event.target.value) })} /></label>}
    {numeric && ordered && condition.number != null && <p id={`${noteId}-hysteresis`} className="muted wide">
      {hysteresisText(operator, condition.number, condition.recoveryNumber, condition.unit)}</p>}
    {status && (primary?.states.length
      ? <label>State<select className="input select-input" value={condition.text ?? ''} onChange={event => onChange({ ...condition, text: event.target.value })}>
        {primary.states.map(state => <option key={state} value={state}>{state}</option>)}</select></label>
      : <label>State<Input value={condition.text ?? ''} maxLength={32} onChange={event => onChange({ ...condition, text: event.target.value })} /></label>)}
    {windowed && <label>Within the last (minutes)<Input type="number" min={1} max={1440} value={(condition.windowSeconds ?? 900) / 60}
      onChange={event => onChange({ ...condition, windowSeconds: Math.round(Number(event.target.value) * 60) })} /></label>}
    {operator !== 'eventOccurred' && <label>Ignore readings older than (minutes)<Input type="number" min={1} max={10080}
      value={Math.round(condition.freshnessSeconds / 60)}
      onChange={event => onChange({ ...condition, freshnessSeconds: Math.max(30, Math.round(Number(event.target.value) * 60)) })} /></label>}
    {primary && <p className="muted wide">{primary.provider} reports about every {Math.round(primary.samplingSeconds / 60)} min. Older readings make
      this condition unknown, never false.</p>}
    <Button variant="ghost" onClick={onRemove}>Remove condition</Button>
  </div>
}

/** The preview names signals exactly as the editor does; the server's evidence label is the fallback for signals no longer offered. */
export function RulePreview({ preview, property, labels }: { preview: AlertRulePreview; property: Property; labels?: Map<string, string> }) {
  if (!preview.valid) return <ul className="form-error" role="alert">{preview.errors.map(error => <li key={error}>{error}</li>)}</ul>
  return <section className="rule-preview" aria-label="Rule preview">
    <p>Overall result now: <TruthBadge value={preview.result} /> <span className="muted">Evaluated {formatDateTime(preview.evaluatedAt, property.timeZone)}.
      A preview never creates incidents or notifications.</span></p>
    <div className="table-scroll"><table>
      <thead><tr><th>Condition</th><th>Signal</th><th>Value</th><th>Observed</th><th>Freshness</th><th>Result</th></tr></thead>
      <tbody>{preview.conditions.flatMap(condition => condition.signals.map((signal, at) => <tr key={`${condition.conditionId}-${at}`}>
        <td>{at === 0 ? condition.conditionId : ''}</td><td>{labels?.get(signalKey(signal.signal)) ?? signal.label}</td><td>{evidenceValue(signal)}</td>
        <td>{signal.observedAt ? formatDateTime(signal.observedAt, property.timeZone) : '—'}</td>
        <td>{qualityLabel[signal.quality]}{signal.reason ? ` · ${signal.reason}` : ''}</td>
        <td><TruthBadge value={signal.result} />{at === 0 && condition.signals.length > 1 ? <> condition: <TruthBadge value={condition.result} /></> : null}</td>
      </tr>))}</tbody>
    </table></div>
  </section>
}
