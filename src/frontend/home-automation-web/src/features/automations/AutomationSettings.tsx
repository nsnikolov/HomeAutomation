import { useState } from 'react'
import { useQuery, useQueryClient } from '@tanstack/react-query'
import { AutomationApiError, automationKeys, automationsApi } from '../../shared/automations'
import { ConfirmDialog } from '../../shared/ConfirmDialog'
import type { Property } from '../../shared/types'
import { Card } from '../../shared/ui'
import { AutomationStatus } from './AutomationsSection'

/**
 * The property's live-execution switch, in Settings and for Owners only. Turning it on needs a confirmation that explains the consequences;
 * turning it off returns every rule to simulation at once. Until migration 027 is applied the card is hidden.
 */
export function AutomationSettings({ property }: { property: Property }) {
  const client = useQueryClient()
  const [asking, setAsking] = useState<boolean | null>(null)
  const overview = useQuery({ queryKey: automationKeys.all(property.id), queryFn: ({ signal }) => automationsApi.overview(property.id, signal),
    retry: false })
  if (!overview.data) return null
  const { settings, isOwner } = overview.data
  return <Card className="automation-settings" aria-label="Автоматизации">
    <h2>Автоматизации</h2>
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
