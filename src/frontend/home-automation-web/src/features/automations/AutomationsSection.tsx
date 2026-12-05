import { useEffect, useMemo, useState } from 'react'
import { useSearchParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { alertsApi, groupText, signalIndex } from '../../shared/alerts'
import {
  actionText, AutomationApiError, automationKeys, automationsApi, templateCodes, triggerText, type AutomationOverview, type AutomationRuleInput,
  type AutomationRuleStats, type AutomationRuleView,
} from '../../shared/automations'
import { ActionMenu } from '../../shared/ActionMenu'
import { ConfirmDialog } from '../../shared/ConfirmDialog'
import { formatDateTime } from '../../shared/dates'
import type { Property } from '../../shared/types'
import { Badge, Button, Card } from '../../shared/ui'
import { AutomationEditor, emptyAutomation } from './AutomationEditor'
import { RunHistory } from './RunHistory'
import { EpisodeBanner, EpisodeHistory } from './Episodes'
import { deviceLabel } from '../../shared/deviceLabels'

/** The search parameter the alert templates use to open an automation template here: grid-outage or solar-surplus. */
export const automationTemplateParam = 'automationTemplate'

const requestedCodes: Record<string, string> = { 'grid-outage': templateCodes.gridOutage, 'solar-surplus': templateCodes.solarSurplus }
const templateHints: Record<string, string> = {
  [templateCodes.gridOutage]: 'Шаблонът „Отпадане на мрежата“ иска инвертори с AC вход и поне един бойлер, печка или климатик.',
  [templateCodes.solarSurplus]: 'Шаблонът „Излишък от солар → бойлер“ иска бойлер (eWeLink реле), батерия и AC вход и мощност на батерията от инверторите.',
}

const hours = (value: number) => value.toLocaleString('bg-BG', { maximumFractionDigits: 1 })

/** “Днес: 2 епизода · 1,5 ч · ~3,0 kWh; седмица: …” for an episode rule. */
export function statsText(stats: AutomationRuleStats) {
  const period = (item: AutomationRuleStats['today']) => `${item.episodes} ${item.episodes === 1 ? 'епизод' : 'епизода'} · ${hours(item.hours)} ч` +
    (item.estimatedKwh != null ? ` · ~${hours(item.estimatedKwh)} kWh` : '')
  return `Днес: ${period(stats.today)}; седмица: ${period(stats.week)}${stats.mode === 'simulate' ? ' (симулация)' : ''}`
}

type Editing = { input: AutomationRuleInput; ruleId?: number; revision?: number } | null

/** “Автоматизации: само симулация” (yellow), “активни” (green) or “Спрени” (red), with the stop button. */
export function AutomationStatus({ property, overview }: { property: Property; overview: AutomationOverview }) {
  const client = useQueryClient()
  const [confirmStop, setConfirmStop] = useState(false)
  const { settings } = overview
  const resume = useMutation({
    mutationFn: () => automationsApi.resume(property.id),
    onSuccess: () => client.invalidateQueries({ queryKey: automationKeys.all(property.id) }),
  })
  const tone = settings.stopped ? 'alarm' : settings.live ? 'ok' : 'warn'
  const label = settings.stopped ? 'Спрени' : settings.live ? 'Автоматизации: активни' : 'Автоматизации: само симулация'
  return <div className="automation-status" data-tone={tone} role="status">
    <span className="daikin-chip" data-tone={tone}>{label}</span>
    <span className="muted">{settings.stopped
      ? `Всички автоматизации са спрени${settings.stoppedAt ? ` от ${formatDateTime(settings.stoppedAt, property.timeZone)}` : ''}. Нищо не се оценява и не се изпълнява.`
      : settings.live ? 'Правилата в режим „Изпълнение“ изпращат команди към разрешените устройства.'
        : 'Правилата само записват какво щяха да направят. Не се изпращат команди.'}</span>
    {overview.canManage && !settings.stopped && <Button variant="outline" className="automation-stop" onClick={() => setConfirmStop(true)}>Спри всички</Button>}
    {settings.stopped && overview.isOwner && <Button variant="outline" disabled={resume.isPending} onClick={() => resume.mutate()}>Пусни отново</Button>}
    {resume.isError && <p className="form-error" role="alert">{resume.error instanceof AutomationApiError ? resume.error.message : 'Не успя.'}</p>}
    <ConfirmDialog open={confirmStop} title="Да спра ли всички автоматизации?" confirmLabel="Спри всички" destructive
      onCancel={() => setConfirmStop(false)}
      onConfirm={async () => {
        await automationsApi.stop(property.id)
        setConfirmStop(false)
        await client.invalidateQueries({ queryKey: automationKeys.all(property.id) })
      }}
      errorText={error => error instanceof AutomationApiError ? error.message : 'Автоматизациите не бяха спрени.'}>
      <ul>
        <li>Спират веднага всички правила, включително симулацията.</li>
        <li>Пускането отново е само за Owner. Пропуснатите графици и инциденти не се изпълняват със закъснение.</li>
      </ul>
    </ConfirmDialog>
  </div>
}

export function AutomationsSection({ property }: { property: Property }) {
  const client = useQueryClient()
  const [editing, setEditing] = useState<Editing>(null)
  const [deleting, setDeleting] = useState<AutomationRuleView | null>(null)
  const [notice, setNotice] = useState('')
  const overview = useQuery({ queryKey: automationKeys.all(property.id), queryFn: ({ signal }) => automationsApi.overview(property.id, signal),
    retry: false })
  const devices = useQuery({ queryKey: automationKeys.devices(property.id), queryFn: ({ signal }) => automationsApi.devices(property.id, signal),
    retry: false, enabled: overview.isSuccess })
  const catalog = useQuery({ queryKey: ['property', property.id, 'alerts', 'catalog'], queryFn: ({ signal }) => alertsApi.catalog(property.id, signal),
    retry: false, enabled: overview.isSuccess })
  const templates = useQuery({ queryKey: [...automationKeys.all(property.id), 'templates'], queryFn: ({ signal }) => automationsApi.templates(property.id, signal),
    retry: false, enabled: overview.isSuccess && !!overview.data?.canManage })
  const stats = useQuery({ queryKey: [...automationKeys.all(property.id), 'stats'], queryFn: ({ signal }) => automationsApi.stats(property.id, signal),
    retry: false, enabled: overview.isSuccess })
  const [params, setParams] = useSearchParams()
  const requested = params.get(automationTemplateParam)
  // A template from the alert toolbar opens here as a draft; nothing is saved until the user saves it.
  useEffect(() => {
    if (!requested || !templates.data || !devices.data || !catalog.data) return
    const code = requestedCodes[requested] ?? templateCodes.gridOutage
    const draft = templates.data.find(item => item.templateCode === code)
    if (draft) setEditing({ input: draft })
    else setNotice(templateHints[code]!)
    setParams(current => { const next = new URLSearchParams(current); next.delete(automationTemplateParam); return next }, { replace: true })
  }, [requested, templates.data, devices.data, catalog.data, setParams])
  const labels = useMemo(() => signalIndex(catalog.data ?? []).labels, [catalog.data])
  const names = useMemo(() => new Map((devices.data ?? []).map(device => [device.deviceId, deviceLabel(device)])), [devices.data])
  const targets = useMemo(() => new Map((devices.data ?? []).map(device => [device.deviceId, device])), [devices.data])
  const families = useMemo(() => new Map((overview.data?.incidentFamilies ?? []).map(family => [family.key, family.label])), [overview.data])
  const refresh = () => client.invalidateQueries({ queryKey: automationKeys.all(property.id) })
  const toggle = useMutation({
    mutationFn: (rule: AutomationRuleView) => automationsApi.setEnabled(property.id, rule.id, !rule.enabled, rule.revision),
    onSuccess: (_, rule) => { setNotice(`„${rule.name}“ е ${rule.enabled ? 'изключена' : 'включена'}.`); return refresh() },
    onError: error => setNotice(error instanceof AutomationApiError ? error.message : 'Автоматизацията не беше променена.'),
  })
  const examples = useMutation({
    mutationFn: () => automationsApi.examples(property.id),
    onSuccess: () => { setNotice('Примерите са създадени изключени и в симулация. Прегледай ги и ги включи, когато си готов.'); return refresh() },
    onError: error => setNotice(error instanceof AutomationApiError ? error.message : 'Примерите не бяха създадени.'),
  })

  if (overview.isPending) return <p role="status">Зареждане на автоматизациите…</p>
  if (overview.isError) return <Card className="placeholder"><p className="muted">{overview.error instanceof AutomationApiError
    ? overview.error.message : 'Автоматизациите не могат да се заредят.'}</p></Card>

  const data = overview.data
  if (editing && devices.data && catalog.data) return <AutomationEditor property={property} overview={data} devices={devices.data}
    catalog={catalog.data} initial={editing.input} ruleId={editing.ruleId} revision={editing.revision} onCancel={() => setEditing(null)}
    onSaved={message => { setEditing(null); setNotice(message); void refresh() }} />

  return <section aria-label="Автоматизации" className="automations">
    <AutomationStatus property={property} overview={data} />
    <EpisodeBanner property={property} episodes={data.episodes ?? []} />
    <div className="filters">
      <h2>Правила</h2>
      {data.canManage && <>
        <Button disabled={!devices.data || !catalog.data} onClick={() => { setNotice(''); setEditing({ input: emptyAutomation() }) }}>Нова автоматизация</Button>
        <Button variant="outline" disabled={examples.isPending} onClick={() => examples.mutate()}>Създай примерите</Button>
        {([[templateCodes.gridOutage, 'Шаблон: Отпадане на мрежата'], [templateCodes.solarSurplus, 'Шаблон: Излишък от солар → бойлер']] as const)
          .map(([code, text]) => {
            const draft = templates.data?.find(item => item.templateCode === code)
            return <Button key={code} variant="outline" disabled={!draft || !devices.data || !catalog.data}
              title={templates.data && !draft ? templateHints[code] : undefined}
              onClick={() => { setNotice(''); setEditing({ input: draft! }) }}>{text}</Button>
          })}
      </>}
    </div>
    {notice && <p role="status" className="notice">{notice}</p>}
    {!data.canManage && <p className="muted">Можеш да разглеждаш автоматизациите. Owner, Admin и Operator могат да ги променят.</p>}
    {data.rules.length === 0 ? <Card className="placeholder"><p className="muted">Още няма автоматизации. Създай примерите или нова автоматизация.</p></Card>
      : <div className="table-scroll"><table className="rules-table automation-table">
        <thead><tr><th>Име</th><th>Включена</th><th>Режим</th><th>Тригер</th><th>Действия</th><th>Последно</th>
          <th><span className="sr-only">Действия с правилото</span></th></tr></thead>
        <tbody>{data.rules.map(rule => <tr key={rule.id}>
          <td><strong>{rule.name}</strong>{rule.priority !== 0 && <small className="muted"> · приоритет {rule.priority}</small>}
            {rule.warnings.map(warning => <p key={warning} className="automation-warning">{warning}</p>)}
            {stats.data?.find(item => item.ruleId === rule.id) && <p className="muted automation-stats">
              {statsText(stats.data.find(item => item.ruleId === rule.id)!)}</p>}</td>
          <td>{data.canManage
            ? <button type="button" role="switch" aria-checked={rule.enabled} aria-label={`${rule.name} включена`} className="switch"
              disabled={toggle.isPending} onClick={() => toggle.mutate(rule)}>{rule.enabled ? 'Вкл.' : 'Изкл.'}</button>
            : rule.enabled ? 'Вкл.' : 'Изкл.'}</td>
          <td><Badge className={rule.effectiveMode === 'live' ? 'tone-ok' : 'tone-neutral'}>{rule.effectiveMode === 'live' ? 'Изпълнение' : 'Симулация'}</Badge></td>
          <td className="rule-summary-cell">{rule.endTrigger
            ? <>Начало: {triggerText(rule.trigger, families, group => groupText(group, labels))}<br />
              Край: {triggerText(rule.endTrigger, families, group => groupText(group, labels))}</>
            : triggerText(rule.trigger, families, group => groupText(group, labels))}</td>
          <td><ul className="automation-actions">{rule.actions.map((action, index) => <li key={index}>{actionText(action, names)}</li>)}</ul></td>
          <td>{rule.status.lastFiredAt ? formatDateTime(rule.status.lastFiredAt, property.timeZone) : 'Никога'}</td>
          <td>{data.canManage && <ActionMenu label={`Действия за ${rule.name}`} items={[
            { label: 'Редактирай…', onSelect: () => { setNotice(''); setEditing({ input: { ...rule }, ruleId: rule.id, revision: rule.revision }) } },
            { label: 'Изтрий…', destructive: true, onSelect: () => setDeleting(rule) },
          ]} />}</td>
        </tr>)}</tbody>
      </table></div>}

    <EpisodeHistory property={property} devices={targets} />
    <RunHistory property={property} rules={data.rules} devices={devices.data ?? []} />

    <ConfirmDialog open={deleting !== null} title={`Да изтрия ли „${deleting?.name ?? ''}“?`} confirmLabel="Изтрий" destructive
      onCancel={() => setDeleting(null)}
      onConfirm={async () => {
        await automationsApi.remove(property.id, deleting!.id, deleting!.revision)
        setNotice(`„${deleting!.name}“ е изтрита.`)
        setDeleting(null)
        await refresh()
      }}
      errorText={error => error instanceof AutomationApiError ? error.message : 'Автоматизацията не беше изтрита.'}>
      <p>Правилото спира. Историята на изпълненията му се пази.</p>
    </ConfirmDialog>
  </section>
}
