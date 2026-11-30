import { useMemo, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Settings2 } from 'lucide-react'
import { api, ApiError } from '../shared/api'
import { PageHeader } from '../shared/PageHeader'
import type { DashboardSource, Property } from '../shared/types'
import { Button, Card } from '../shared/ui'
import { useStoredChoice, ViewToggle } from '../shared/ViewToggle'
import { DashboardEditor, dashboardKey } from './DashboardEditor'
import { DashboardGroups, useDashboardTime, type DashboardMode } from './DashboardWidgets'

const emptySources: DashboardSource[] = []
export const dashboardViewKey = 'homeautomation:dashboard-view'
const modes = [['compact', 'Compact'], ['detailed', 'Detailed']] as const

type DashboardProps = { property: Property; live: boolean; email: string }

export function Dashboard(props: DashboardProps) {
  return <PropertyDashboard key={JSON.stringify([props.email, props.property.id])} {...props} />
}

function PropertyDashboard({ property, live }: DashboardProps) {
  const [editing, setEditing] = useState(false)
  const [mode, setMode] = useStoredChoice<DashboardMode>(dashboardViewKey, ['compact', 'detailed'], 'compact')
  const query = useQuery({
    queryKey: dashboardKey(property.id),
    queryFn: ({ signal }) => api.dashboard(property.id, signal),
    refetchInterval: live ? 30000 : 10000,
  })
  const snapshot = query.data
  const listedSources = snapshot?.sources ?? emptySources
  const sources = useMemo(() => new Map(listedSources.map(source => [source.key, source])), [listedSources])
  const now = useDashboardTime(listedSources)
  const hasGroups = snapshot?.groups.some(group => !group.hidden)
  return <>
    <PageHeader title="Dashboard" actions={hasGroups && !editing && <div className="monitor-header-actions">
      <ViewToggle value={mode} onChange={setMode} options={modes} label="Dashboard display mode"
        title="Detailed shows the source and time under each value." />
      {snapshot?.canEdit && <Button variant="outline" onClick={() => setEditing(true)}>
        <Settings2 size={16} />Configure dashboard
      </Button>}
    </div>} />
    {query.isPending && <p role="status">Loading dashboard…</p>}
    {query.isError && <p className="notice" role="alert">
      {(query.error instanceof ApiError && query.error.detail) || 'The dashboard could not be refreshed.'}
      {' '}<Button type="button" variant="outline" onClick={() => void query.refetch()}>Retry</Button>
    </p>}
    {snapshot && (editing && snapshot.canEdit ? <DashboardEditor property={property} snapshot={snapshot} done={() => setEditing(false)} />
      : hasGroups ? <DashboardGroups groups={snapshot.groups} sources={sources} property={property} now={now} mode={mode} />
      : <Card className="monitor-empty">
        <h2>No monitoring widgets yet</h2>
        <p>{snapshot.canEdit ? 'Create a group and choose measurements from devices assigned to this property.'
          : 'A property operator can configure this dashboard.'}</p>
        {snapshot.canEdit && <Button onClick={() => setEditing(true)}><Settings2 size={16} />Configure dashboard</Button>}
      </Card>)}
  </>
}
