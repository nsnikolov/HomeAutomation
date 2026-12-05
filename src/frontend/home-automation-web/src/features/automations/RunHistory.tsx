import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import {
  actionText, AutomationApiError, automationKeys, automationsApi, phaseLabels, reasonLabels, resultLabels, type AutomationResult, type AutomationRuleView,
  type AutomationRun, type AutomationTarget,
} from '../../shared/automations'
import { formatDateTime } from '../../shared/dates'
import type { Property } from '../../shared/types'
import { Badge, Card } from '../../shared/ui'
import { deviceLabel } from '../../shared/deviceLabels'

const resultTone: Record<AutomationResult, string> = {
  wouldRun: 'tone-info', wouldRestore: 'tone-info', sent: 'tone-info', confirmed: 'tone-ok', failed: 'tone-alarm', skipped: 'tone-neutral',
}

function triggerLabel(run: AutomationRun, timeZone: string) {
  const phase = run.phase && phaseLabels[run.phase]
  if (phase) return `Епизод: ${phase.toLowerCase()}`
  const at = run.trigger?.at ? formatDateTime(run.trigger.at, timeZone) : null
  if (run.triggerKind === 'schedule') return `График${at ? ` (${at})` : ''}`
  if (run.triggerKind === 'incident') return `Инцидент${at ? ` (${at})` : ''}`
  return `Условие${at ? ` (данни от ${at})` : ''}`
}

/** Every decision the engine made: when, which rule and trigger, the action, the mode, the result and why an action was skipped. */
export function RunHistory({ property, rules, devices }: { property: Property; rules: AutomationRuleView[]; devices: AutomationTarget[] }) {
  const [ruleId, setRuleId] = useState('')
  const [deviceId, setDeviceId] = useState('')
  const [result, setResult] = useState('')
  const filters = { ruleId: ruleId ? Number(ruleId) : undefined, deviceId: deviceId ? Number(deviceId) : undefined, result: result || undefined }
  const runs = useQuery({
    queryKey: [...automationKeys.all(property.id), 'runs', filters],
    queryFn: ({ signal }) => automationsApi.runs(property.id, filters, signal), retry: false,
  })
  const names = new Map(devices.map(device => [device.deviceId, deviceLabel(device)]))
  return <section aria-label="История на изпълненията" className="automation-history">
    <div className="filters">
      <h2>История на изпълненията</h2>
      <label>Правило<select className="input select-input" value={ruleId} onChange={event => setRuleId(event.target.value)}>
        <option value="">Всички</option>{rules.map(rule => <option key={rule.id} value={rule.id}>{rule.name}</option>)}</select></label>
      <label>Устройство<select className="input select-input" value={deviceId} onChange={event => setDeviceId(event.target.value)}>
        <option value="">Всички</option>{devices.map(device => <option key={device.deviceId} value={device.deviceId}>{deviceLabel(device)}</option>)}</select></label>
      <label>Резултат<select className="input select-input" value={result} onChange={event => setResult(event.target.value)}>
        <option value="">Всички</option>
        {(Object.keys(resultLabels) as AutomationResult[]).map(value => <option key={value} value={value}>{resultLabels[value]}</option>)}
      </select></label>
    </div>
    {runs.isPending ? <p role="status">Зареждане на историята…</p>
      : runs.isError ? <p className="form-error">{runs.error instanceof AutomationApiError ? runs.error.message : 'Историята не може да се зареди.'}</p>
        : runs.data.length === 0 ? <Card className="placeholder"><p className="muted">Няма записани изпълнения.</p></Card>
          : <div className="table-scroll"><table className="rules-table">
            <thead><tr><th>Време</th><th>Правило</th><th>Тригер</th><th>Действие</th><th>Режим</th><th>Резултат</th><th>Причина</th></tr></thead>
            <tbody>{runs.data.map(run => <tr key={run.id}>
              <td>{formatDateTime(run.occurredAt, property.timeZone)}</td>
              <td>{run.ruleName}</td>
              <td title={run.trigger?.summary}>{triggerLabel(run, property.timeZone)}</td>
              <td>{actionText(run, new Map([[run.deviceId, run.deviceName], ...names]))}</td>
              <td>{run.mode === 'live' ? 'Изпълнение' : 'Симулация'}</td>
              <td><Badge className={resultTone[run.result]}>{resultLabels[run.result]}</Badge></td>
              <td>{run.reason ? <>{reasonLabels[run.reason] ?? run.reason}{run.reasonDetail && <small className="muted"> · {run.reasonDetail}</small>}</> : '—'}</td>
            </tr>)}</tbody>
          </table></div>}
  </section>
}
