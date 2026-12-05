import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { formatDateTime } from '../../shared/dates'
import { defaultPush, PushError, pushApi, pushSupport, subscribeThisDevice, type PushPreferences } from '../../shared/push'
import { Button, Card, Input } from '../../shared/ui'

const errorText = (error: unknown, fallback: string) => error instanceof PushError ? error.message : fallback

/** The user's push devices: subscribe this browser, send a test, and remove devices. */
export function PushDevices({ timeZone }: { timeZone: string }) {
  const client = useQueryClient()
  const support = pushSupport()
  const key = useQuery({ queryKey: ['push', 'key'], queryFn: ({ signal }) => pushApi.key(signal), retry: false })
  const devices = useQuery({ queryKey: ['push', 'devices'], queryFn: ({ signal }) => pushApi.devices(signal), retry: false })
  const [message, setMessage] = useState('')
  const refresh = () => Promise.all([client.invalidateQueries({ queryKey: ['push'] }), client.invalidateQueries({ queryKey: ['notifications', 'preferences'] })])
  const subscribe = useMutation({
    mutationFn: () => subscribeThisDevice(key.data!.publicKey!),
    onSuccess: async () => { setMessage('Push е включен на това устройство.'); await refresh() },
    onError: error => setMessage(errorText(error, 'Абонаментът не успя.')),
  })
  const test = useMutation({
    mutationFn: () => pushApi.test(),
    onSuccess: async result => {
      setMessage(result.sent > 0 ? `Тестовото известие е изпратено до ${result.sent} ${result.sent === 1 ? 'устройство' : 'устройства'}.`
        : 'Няма устройство, което да приеме известието.' + (result.removed > 0 ? ` Премахнати изтекли абонаменти: ${result.removed}.` : ''))
      await refresh()
    },
    onError: error => setMessage(errorText(error, 'Тестовото известие не беше изпратено.')),
  })
  const remove = useMutation({ mutationFn: (id: number) => pushApi.remove(id), onSuccess: refresh, onError: error => setMessage(errorText(error, 'Устройството не беше премахнато.')) })
  return <Card className="notification-settings" aria-label="Push известия">
    <h2>Push известия на телефона</h2>
    <p className="muted">Известия от сървъра дори когато приложението е затворено (Chrome на Android и други браузъри с Web Push).</p>
    {support === 'insecure' ? <p className="automation-warning">Push работи само през HTTPS. Отвори приложението през HTTPS адреса му.</p>
      : support === 'unsupported' ? <p className="automation-warning">Този браузър не поддържа push известия.</p>
        : key.data && !key.data.available ? <p className="automation-warning">{key.data.reason ?? 'Push не е наличен на сървъра.'}</p>
          : key.isError ? <p className="automation-warning">{errorText(key.error, 'Push не е наличен.')}</p> : null}
    <div className="filters">
      <Button disabled={support !== 'supported' || !key.data?.available || subscribe.isPending} onClick={() => subscribe.mutate()}>
        Включи push на това устройство</Button>
      <Button variant="outline" disabled={!devices.data?.length || test.isPending} onClick={() => test.mutate()}>Изпрати тестово известие</Button>
    </div>
    {message && <p role="status" className="notice">{message}</p>}
    {devices.data && devices.data.length > 0 && <div className="table-scroll"><table className="rules-table">
      <thead><tr><th>Устройство</th><th>Услуга</th><th>Добавено</th><th>Последно доставено</th><th><span className="sr-only">Действия</span></th></tr></thead>
      <tbody>{devices.data.map(device => <tr key={device.id}>
        <td>{device.label}{device.failures > 0 && <small className="muted"> · неуспешни опити {device.failures}</small>}</td>
        <td>{device.service}</td>
        <td>{formatDateTime(device.createdAt, timeZone)}</td>
        <td>{device.lastSuccessAt ? formatDateTime(device.lastSuccessAt, timeZone) : '—'}</td>
        <td><Button variant="ghost" aria-label={`Премахни ${device.label}`} disabled={remove.isPending} onClick={() => remove.mutate(device.id)}>Премахни</Button></td>
      </tr>)}</tbody>
    </table></div>}
    {devices.data?.length === 0 && <p className="muted">Още няма абонирани устройства.</p>}
  </Card>
}

/** What is sent by push, saved with the other notification settings. */
export function PushChoices({ value, onChange }: { value: PushPreferences | null | undefined; onChange: (push: PushPreferences) => void }) {
  const push = { ...defaultPush, ...value }
  const set = (patch: Partial<PushPreferences>) => onChange({ ...push, ...patch })
  return <fieldset className="rule-policy push-choices"><legend>Какво се праща по push</legend>
    <label className="check"><input type="checkbox" checked={push.enabled} onChange={event => set({ enabled: event.target.checked })} />Push е включен</label>
    {([['gridEpisodes', 'Отпадане и връщане на мрежата (епизод)'], ['automationProblems', 'Неуспешно действие или връщане на автоматизация'],
      ['reports', 'Дневно и седмично енергийно резюме'], ['surplusEpisodes', 'Начало и край на „Излишък от солар“'],
      ['otherEpisodes', 'Начало и край на други епизоди']] as const).map(([field, label]) =>
      <label key={field} className="check"><input type="checkbox" checked={push[field]} onChange={event => set({ [field]: event.target.checked })} />{label}</label>)}
    <label>Инциденти от аларми от<select className="input select-input" value={push.incidentMinSeverity}
      onChange={event => set({ incidentMinSeverity: event.target.value as PushPreferences['incidentMinSeverity'] })}>
      <option value="info">Info нагоре</option><option value="warning">Warning нагоре</option><option value="critical">само Critical</option>
    </select></label>
    <label className="check"><input type="checkbox" checked={push.quietHours} onChange={event => set({ quietHours: event.target.checked })} />Тихи часове
      (без Critical)</label>
    {push.quietHours && <>
      <label>От (чч:мм)<Input value={push.quietFrom} maxLength={5} onChange={event => set({ quietFrom: event.target.value })} /></label>
      <label>До (чч:мм)<Input value={push.quietTo} maxLength={5} onChange={event => set({ quietTo: event.target.value })} /></label>
    </>}
    <p className="muted">Часовете са по местно време на имота. Известие в тихите часове не се праща и по-късно; остава в камбанката.</p>
  </fieldset>
}
