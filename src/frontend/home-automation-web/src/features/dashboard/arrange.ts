import type { DashboardGroup, DashboardWidget } from '../../shared/types'

/**
 * Pure moves for the dashboard's Arrange mode. The order lives in the layout itself (array order, stored as `position` by the
 * server), so a move returns a new `groups` array to save through the existing dashboard API; nothing else in the layout changes.
 * A widget keeps 1–16 tiles (the server's rule), so a move that would empty or overfill one is refused with a reason.
 */
export type MoveResult = { groups: DashboardGroup[] } | { error: string }
/** The tile order of one layout: group → widget → tile ids. */
export type Arrangement = { id: string; widgets: { id: string; values: string[] }[] }[]

export const maxTilesPerWidget = 16
export const lastTileMessage = 'Това е единствената плочка в уиджета. Уиджетът трябва да има поне една плочка.'
export const fullWidgetMessage = `Уиджетът вече има ${maxTilesPerWidget} плочки.`

const visibleGroups = (groups: readonly DashboardGroup[]) => groups.filter(group => !group.hidden)
/** Widgets in the order they appear on the dashboard (hidden groups are not shown and are skipped). */
export const visibleWidgets = (groups: readonly DashboardGroup[]) => visibleGroups(groups).flatMap(group => group.widgets)

/** The navigation destination must stay one of the widget's own measurements. */
function withNavigation(widget: DashboardWidget): DashboardWidget {
  return widget.navigationSource === null || widget.values.some(value => value.sourceKey === widget.navigationSource)
    ? widget : { ...widget, navigationSource: null }
}

function locate(groups: readonly DashboardGroup[], valueId: string) {
  for (const group of groups) for (const widget of group.widgets) {
    const index = widget.values.findIndex(value => value.id === valueId)
    if (index >= 0) return { widget, index }
  }
  return undefined
}

/**
 * Moves a tile into the gap `gap` (0 = before the first tile … length = after the last) of a widget, counted in that widget's
 * current list. Moving within the same widget accounts for the tile's own place. Returns the same array when nothing changes.
 */
export function moveTile(groups: DashboardGroup[], valueId: string, widgetId: string, gap: number): MoveResult {
  const from = locate(groups, valueId)
  const target = groups.flatMap(group => group.widgets).find(widget => widget.id === widgetId)
  if (!from || !target) return { groups }
  const value = from.widget.values[from.index]
  if (from.widget.id === target.id) {
    const to = Math.max(0, Math.min(gap > from.index ? gap - 1 : gap, target.values.length - 1))
    if (to === from.index) return { groups }
    const values = target.values.filter(item => item.id !== valueId)
    values.splice(to, 0, value)
    return { groups: replaceWidgets(groups, { [target.id]: { ...target, values } }) }
  }
  if (from.widget.values.length <= 1) return { error: lastTileMessage }
  if (target.values.length >= maxTilesPerWidget) return { error: fullWidgetMessage }
  const values = [...target.values]
  values.splice(Math.max(0, Math.min(gap, values.length)), 0, value)
  return { groups: replaceWidgets(groups, {
    [from.widget.id]: withNavigation({ ...from.widget, values: from.widget.values.filter(item => item.id !== valueId) }),
    [target.id]: { ...target, values },
  }) }
}

function replaceWidgets(groups: DashboardGroup[], changed: Record<string, DashboardWidget>) {
  return groups.map(group => group.widgets.some(widget => changed[widget.id])
    ? { ...group, widgets: group.widgets.map(widget => changed[widget.id] ?? widget) } : group)
}

/**
 * One step earlier (-1) or later (+1) in reading order: within the widget, then across into the neighbouring shown widget, whose
 * group may differ (to the end of the previous widget, or the start of the next one).
 */
export function stepTile(groups: DashboardGroup[], valueId: string, direction: -1 | 1): MoveResult {
  const from = locate(groups, valueId)
  if (!from) return { groups }
  const next = from.index + direction
  if (next >= 0 && next < from.widget.values.length) return moveTile(groups, valueId, from.widget.id, direction > 0 ? next + 1 : next)
  return jumpTile(groups, valueId, direction)
}

/** Into the previous shown widget (at its end) or the next one (at its start); the edge of the dashboard is a no-op. */
export function jumpTile(groups: DashboardGroup[], valueId: string, direction: -1 | 1): MoveResult {
  const from = locate(groups, valueId)
  if (!from) return { groups }
  const widgets = visibleWidgets(groups)
  const neighbour = widgets[widgets.findIndex(widget => widget.id === from.widget.id) + direction]
  if (!neighbour) return { groups }
  return moveTile(groups, valueId, neighbour.id, direction > 0 ? 0 : neighbour.values.length)
}

/**
 * Moves a group into gap `gap` of the shown groups (0 = before the first shown group … n = after the last). Hidden groups keep
 * their places relative to the others.
 */
export function moveGroup(groups: DashboardGroup[], groupId: string, gap: number): DashboardGroup[] {
  const shown = visibleGroups(groups)
  const from = shown.findIndex(group => group.id === groupId)
  if (from < 0 || gap < 0 || gap > shown.length || gap === from || gap === from + 1) return groups
  const moving = shown[from]
  const rest = groups.filter(group => group.id !== groupId)
  const before = shown[gap]
  const index = before ? rest.indexOf(before) : rest.indexOf(shown[shown.length - 1]) + 1
  return [...rest.slice(0, index), moving, ...rest.slice(index)]
}

/** One shown group up (-1) or down (+1). */
export function stepGroup(groups: DashboardGroup[], groupId: string, direction: -1 | 1) {
  const from = visibleGroups(groups).findIndex(group => group.id === groupId)
  return from < 0 ? groups : moveGroup(groups, groupId, direction > 0 ? from + 2 : from - 1)
}

export const arrangementOf = (groups: readonly DashboardGroup[]): Arrangement =>
  groups.map(group => ({ id: group.id, widgets: group.widgets.map(widget => ({ id: widget.id, values: widget.values.map(value => value.id) })) }))

export const sameArrangement = (a: readonly DashboardGroup[], b: readonly DashboardGroup[]) =>
  JSON.stringify(arrangementOf(a)) === JSON.stringify(arrangementOf(b))

/**
 * Puts the current layout back into an earlier order (Undo, and the order from before Arrange mode). Only positions change: titles,
 * tile settings and anything added since keep their current values; an item the earlier order does not know keeps its place.
 */
export function applyArrangement(groups: DashboardGroup[], order: Arrangement): DashboardGroup[] {
  const groupRank = new Map(order.map((group, index) => [group.id, index]))
  const widgetHome = new Map(order.flatMap(group => group.widgets.map((widget, index) => [widget.id, { group: group.id, index }] as const)))
  const valueHome = new Map(order.flatMap(group => group.widgets.flatMap(widget =>
    widget.values.map((value, index) => [value, { widget: widget.id, index }] as const))))
  const groupIds = new Set(groups.map(group => group.id))
  const widgetIds = new Set(groups.flatMap(group => group.widgets.map(widget => widget.id)))
  const allWidgets = groups.flatMap(group => group.widgets.map(widget => ({ widget, group: group.id })))
  const allValues = allWidgets.flatMap(({ widget }) => widget.values.map(value => ({ value, widget: widget.id })))
  const rank = <T,>(items: T[], key: (item: T) => number | undefined) => items
    .map((item, position) => ({ item, position, key: key(item) }))
    .sort((a, b) => (a.key ?? a.position) - (b.key ?? b.position) || a.position - b.position).map(entry => entry.item)

  return rank(groups, group => groupRank.get(group.id)).map(group => {
    const homeOf = (id: string, current: string) => {
      const home = widgetHome.get(id)?.group
      return home && groupIds.has(home) ? home : current
    }
    const widgets = rank(allWidgets.filter(entry => homeOf(entry.widget.id, entry.group) === group.id),
      entry => widgetHome.get(entry.widget.id)?.index).map(({ widget }) => {
      const valueOwner = (id: string, current: string) => {
        const home = valueHome.get(id)?.widget
        return home && widgetIds.has(home) ? home : current
      }
      const values = rank(allValues.filter(entry => valueOwner(entry.value.id, entry.widget) === widget.id),
        entry => valueHome.get(entry.value.id)?.index).map(entry => entry.value)
      return withNavigation({ ...widget, values })
    })
    return { ...group, widgets }
  })
}
