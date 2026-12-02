import { useState, type ReactNode } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Zap } from 'lucide-react'
import { AutomationApiError, automationKeys, automationsApi } from '../../shared/automations'
import type { ActionMenuItem } from '../../shared/ActionMenu'
import { ConfirmDialog } from '../../shared/ConfirmDialog'

/**
 * “Разреши автоматизация” for a Daikin or eWeLink card: a ⋯ menu item for property Owners (turning it on asks for confirmation), a small
 * icon on the card while it is allowed, and the confirmation dialog. Until migration 027 is applied the queries fail quietly and nothing shows.
 */
export function useDeviceAutomation(property: number, provider: 'daikin' | 'ewelink', publicId: string, name: string): {
  items: ActionMenuItem[]; badge: ReactNode; dialog: ReactNode
} {
  const client = useQueryClient()
  const [asking, setAsking] = useState(false)
  const overview = useQuery({ queryKey: automationKeys.all(property), queryFn: ({ signal }) => automationsApi.overview(property, signal),
    retry: false, staleTime: 60_000 })
  const devices = useQuery({ queryKey: automationKeys.devices(property), queryFn: ({ signal }) => automationsApi.devices(property, signal),
    retry: false, staleTime: 60_000, enabled: overview.isSuccess })
  const target = devices.data?.find(device => device.provider === provider && device.publicId === publicId)
  const change = useMutation({
    mutationFn: (allow: boolean) => automationsApi.setDevice(property, target!.deviceId, allow),
    onSettled: () => client.invalidateQueries({ queryKey: automationKeys.all(property) }),
  })
  const allowed = !!target?.allowAutomation
  const items: ActionMenuItem[] = overview.data?.isOwner && target?.eligible ? [{
    label: 'Разреши автоматизация', checked: allowed, disabled: change.isPending,
    onSelect: () => allowed ? change.mutate(false) : setAsking(true),
  }] : []
  const badge = allowed ? <span className="automation-badge" role="img" aria-label="Автоматизацията е разрешена" title="Автоматизацията е разрешена">
    <Zap size={13} aria-hidden /></span> : null
  const dialog = <>
    {change.isError && !asking && <p className="daikin-feedback" data-kind="error" role="alert">Настройката за автоматизация не беше запазена.</p>}
    <ConfirmDialog open={asking} title={`Да разреша ли автоматизация за ${name}?`} confirmLabel="Разреши" cancelLabel="Отказ"
      onCancel={() => setAsking(false)}
      onConfirm={async () => { await change.mutateAsync(true); setAsking(false) }}
      errorText={error => error instanceof AutomationApiError ? error.message : 'Настройката не беше запазена.'}>
      <ul>
        <li>Автоматизациите ще могат да избират това устройство като цел.</li>
        <li>Докато „Реално изпълнение“ в Settings е изключено, правилата само симулират и не изпращат команди.</li>
        <li>При реално изпълнение командите минават без диалога за потвърждение, но със същите проверки и одит като ръчните.</li>
      </ul>
    </ConfirmDialog>
  </>
  return { items, badge, dialog }
}
