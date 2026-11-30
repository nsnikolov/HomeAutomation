import { Fragment } from 'react'
import type { DashboardGroup, DashboardSource, DashboardWidget, Property } from '../shared/types'
import { DashboardTile } from './dashboard/DashboardTile'

export { dashboardFreshness, providerNames, useDashboardTime } from './dashboard/model'
export type DashboardMode = 'compact' | 'detailed'

/**
 * The dashboard as one CSS grid with a fixed row height: group and widget titles are full-width headings in the same grid, and
 * each tile takes 1 or 2 columns and rows by its size. New readings change only the values, never the layout.
 */
export function DashboardGroups({ groups, sources, property, now, mode = 'compact' }: {
  groups: DashboardGroup[]; sources: ReadonlyMap<string, DashboardSource>; property: Property; now: number; mode?: DashboardMode
}) {
  return <div className="dash-container"><div className="dash-grid" data-mode={mode}>
    {groups.filter(group => !group.hidden).map(group => <section key={group.id} className="dash-section" aria-labelledby={`group-${group.id}`}>
      <h2 id={`group-${group.id}`} className="dash-heading dash-group-heading">{group.title}</h2>
      {group.widgets.length ? group.widgets.map(widget => <WidgetTiles key={widget.id} widget={widget} sources={sources}
        property={property} now={now} detailed={mode === 'detailed'} />)
        : <p className="muted dash-heading">This group has no widgets.</p>}
    </section>)}
  </div></div>
}

function WidgetTiles({ widget, sources, property, now, detailed, preview = false }: {
  widget: DashboardWidget; sources: ReadonlyMap<string, DashboardSource>; property: Property; now: number; detailed: boolean
  preview?: boolean
}) {
  return <Fragment>
    <h3 className="dash-heading dash-widget-heading">{widget.title}</h3>
    {widget.values.map(value => <DashboardTile key={value.id} value={value} sources={sources} now={now} timeZone={property.timeZone}
      propertyId={property.id} detailed={detailed} preview={preview} />)}
  </Fragment>
}

/** The editor's preview of one widget: its tiles in the dashboard grid, without navigation. */
export function WidgetPreview({ widget, sources, property, now }: {
  widget: DashboardWidget; sources: ReadonlyMap<string, DashboardSource>; property: Property; now: number
}) {
  return <div className="dash-container"><div className="dash-grid" data-mode="detailed">
    <WidgetTiles widget={widget} sources={sources} property={property} now={now} detailed preview />
  </div></div>
}
