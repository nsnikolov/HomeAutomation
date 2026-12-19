import { useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { AutomationApiError, automationKeys, automationsApi } from '../../shared/automations'
import { ConfirmDialog } from '../../shared/ConfirmDialog'
import type { Property } from '../../shared/types'
import { Button, Card, Input } from '../../shared/ui'
import { AutomationStatus } from './AutomationsSection'

/**
 * The property's live-execution switch, in Settings and for Owners only. Turning it on needs a confirmation that explains the consequences;
 * turning it off returns every rule to simulation at once. Until migration 027 is applied the card is hidden.
 */
export function AutomationSettings({ property }: { property: Property }) {
  const client = useQueryClient()
  const [asking, setAsking] = useState<boolean | null>(null)
  const [location, setLocation] = useState<{ latitude: string; longitude: string } | null>(null)
  const [locationMessage, setLocationMessage] = useState('')
  const overview = useQuery({ queryKey: automationKeys.all(property.id), queryFn: ({ signal }) => automationsApi.overview(property.id, signal),
    retry: false })
  if (!overview.data) return null
  const { settings, isOwner } = overview.data
  // The Settings section heading names it; the card keeps its accessible name.
  return <Card className="automation-settings" aria-label="Автоматизации">
    <AutomationStatus property={property} overview={overview.data} />
    <label className="check">
      <input type="checkbox" role="switch" checked={settings.live} disabled={!isOwner} aria-describedby="automation-live-help"
        onChange={event => setAsking(event.target.checked)} />
      Реално изпълнение (automationsLive)
    </label>
    <p id="automation-live-help" className="muted">{isOwner
      ? 'Когато е изключено, всички правила само симулират, каквото и да им е зададено.'
      : 'Само Owner на имота може да включва реалното изпълнение.'} Ръчните команди имат предимство {settings.manualHoldMinutes} мин след
      последната ръчна команда към устройство.</p>
    <h3>Координати на имота</h3>
    <p className="muted">За часови прозорци по слънцето (изгрев и залез). Без координати правилата ползват зададените часове „От“ и „До“.</p>
    <div className="rule-fields">
      <label>Географска ширина<Input inputMode="decimal" disabled={!isOwner} placeholder="42.69751"
        value={location?.latitude ?? (settings.latitude != null ? String(settings.latitude) : '')}
        onChange={event => setLocation({ latitude: event.target.value, longitude: location?.longitude ?? String(settings.longitude ?? '') })} /></label>
      <label>Географска дължина<Input inputMode="decimal" disabled={!isOwner} placeholder="23.32415"
        value={location?.longitude ?? (settings.longitude != null ? String(settings.longitude) : '')}
        onChange={event => setLocation({ longitude: event.target.value, latitude: location?.latitude ?? String(settings.latitude ?? '') })} /></label>
      {isOwner && <Button variant="outline" disabled={!location} onClick={async () => {
        const parse = (text: string) => text.trim() === '' ? null : Number(text.replace(',', '.'))
        try {
          await automationsApi.setLocation(property.id, parse(location!.latitude), parse(location!.longitude))
          setLocation(null)
          setLocationMessage('Координатите са запазени.')
          await client.invalidateQueries({ queryKey: automationKeys.all(property.id) })
        } catch (error) {
          setLocationMessage(error instanceof AutomationApiError ? error.message : 'Координатите не бяха запазени.')
        }
      }}>Запази координатите</Button>}
      {locationMessage && <p role="status" className="muted wide">{locationMessage}</p>}
    </div>
    <ConfirmDialog open={asking !== null} title={asking ? 'Да включа ли реалното изпълнение?' : 'Да върна ли всички правила към симулация?'}
      confirmLabel={asking ? 'Включи реалното изпълнение' : 'Само симулация'} cancelLabel="Отказ" destructive={asking === true}
      onCancel={() => setAsking(null)}
      onConfirm={async () => {
        await automationsApi.setLive(property.id, asking!)
        setAsking(null)
        await client.invalidateQueries({ queryKey: automationKeys.all(property.id) })
      }}
      errorText={error => error instanceof AutomationApiError ? error.message : 'Настройката не беше запазена.'}>
      {asking ? <ul>
        <li>Правилата в режим „Изпълнение“ ще изпращат реални команди към устройствата, които разрешават автоматизация.</li>
        <li>Командите минават без диалога за потвърждение, но със същите проверки, лимити и одит като ръчните.</li>
        <li>Правилата в режим „Симулация“ остават симулация. „Спри всички“ спира всичко веднага.</li>
      </ul> : <p>Командите спират веднага. Правилата продължават да записват какво щяха да направят.</p>}
    </ConfirmDialog>
  </Card>
}
