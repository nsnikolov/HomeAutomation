import { useMemo, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Move, Settings2 } from 'lucide-react'
import { api, ApiError } from '../shared/api'
import { PageHeader } from '../shared/PageHeader'
import { useToast } from '../shared/Toast'
import type { DashboardSource, Property } from '../shared/types'
import { Button, Card } from '../shared/ui'
import { cardViewOptions, useStoredChoice, ViewToggle } from '../shared/ViewToggle'
import { DashboardEditor, dashboardKey } from './DashboardEditor'
import { DashboardGroups, useDashboardTime, type DashboardMode } from './DashboardWidgets'
import { ArrangeActions, ArrangeGroups, useDashboardArrange } from './dashboard/DashboardArrange'

const emptySources: DashboardSource[] = []
export const dashboardViewKey = 'homeautomation:dashboard-view'

type DashboardProps = { property: Property; live: boolean; email: string }

export function Dashboard(props: DashboardProps) {
  return <PropertyDashboard key={JSON.stringify([props.email, props.property.id])} {...props} />
}

function PropertyDashboard({ property, live }: DashboardProps) {
  const [editing, setEditing] = useState(false)
  const [mode, setMode] = useStoredChoice<DashboardMode>(dashboardViewKey, ['compact', 'detailed'], 'compact')
  const toast = useToast(6000)
  const arrange = useDashboardArrange(property.id, toast.show)
  const query = useQuery({
    queryKey: dashboardKey(property.id),
    queryFn: ({ signal }) => api.dashboard(property.id, signal),
    // Paused while an order is being saved, so a refetch cannot briefly show the previous order.
    refetchInterval: arrange.busy ? false : live ? 30000 : 10000,
  })
  const snapshot = query.data
  const listedSources = snapshot?.sources ?? emptySources
  const sources = useMemo(() => new Map(listedSources.map(source => [source.key, source])), [listedSources])
  const now = useDashboardTime(listedSources)
  const hasGroups = snapshot?.groups.some(group => !group.hidden)
  const arranging = arrange.active && !!snapshot?.canEdit && !!hasGroups
  return <>
    <PageHeader title="Dashboard" actions={hasGroups && !editing && <div className="monitor-header-actions">
      <ViewToggle value={mode} onChange={setMode} options={cardViewOptions} label="Изглед на таблото"
        title="Подробно показва източника и часа под всяка стойност." />
      {arranging ? <ArrangeActions session={arrange} /> : snapshot?.canEdit && <>
        <Button variant="outline" onClick={arrange.start} title="Подреди плочките и групите с влачене или от клавиатурата">
          <Move size={16} />Подреди
        </Button>
        <Button variant="outline" onClick={() => setEditing(true)}>
          <Settings2 size={16} />Configure dashboard
        </Button>
      </>}
    </div>} />
    {arranging && <p className="notice dash-arrange-note">
      Влачи плочка или група за дръжката ⠿, или я вземи с Space/Enter, мести я със стрелките и я пусни с Enter (Esc отказва).
      Всяко пускане се записва веднага.
    </p>}
    {arrange.finished && !arranging && !editing && <p className="notice dash-arrange-note" role="status">
      <span>Новата подредба е запазена.</span>
      <Button type="button" variant="outline" disabled={arrange.busy} onClick={arrange.revert}>Върни подредбата от преди режима</Button>
      <Button type="button" variant="ghost" onClick={arrange.dismiss}>Скрий</Button>
    </p>}
    {query.isPending && <p role="status">Loading dashboard…</p>}
    {query.isError && <p className="notice" role="alert">
      {(query.error instanceof ApiError && query.error.detail) || 'The dashboard could not be refreshed.'}
      {' '}<Button type="button" variant="outline" onClick={() => void query.refetch()}>Retry</Button>
    </p>}
    {snapshot && (editing && snapshot.canEdit ? <DashboardEditor property={property} snapshot={snapshot} done={() => setEditing(false)} />
      : arranging ? <ArrangeGroups groups={snapshot.groups} sources={sources} property={property} now={now} mode={mode}
        busy={arrange.busy} commit={arrange.commit} refuse={message => toast.show(message, 'info')} />
      : hasGroups ? <DashboardGroups groups={snapshot.groups} sources={sources} property={property} now={now} mode={mode} />
      : <Card className="monitor-empty">
        <h2>No monitoring widgets yet</h2>
        <p>{snapshot.canEdit ? 'Create a group and choose measurements from devices assigned to this property.'
          : 'A property operator can configure this dashboard.'}</p>
        {snapshot.canEdit && <Button onClick={() => setEditing(true)}><Settings2 size={16} />Configure dashboard</Button>}
      </Card>)}
    {toast.element}
  </>
}
