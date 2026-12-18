import { Fragment, useEffect, useRef, useState, type KeyboardEvent, type PointerEvent } from 'react'
import { useIsMutating, useMutation, useQueryClient } from '@tanstack/react-query'
import { Check, GripVertical, RotateCcw, Undo2 } from 'lucide-react'
import { ActionMenu } from '../../shared/ActionMenu'
import { api, ApiError } from '../../shared/api'
import type { DashboardGroup, DashboardSnapshot, DashboardSource, DashboardValue, Property } from '../../shared/types'
import { Button } from '../../shared/ui'
import { metricLabels } from '../Devices'
import { DashboardTile } from './DashboardTile'
import {
  applyArrangement, arrangementOf, jumpTile, moveGroup, moveTile, sameArrangement, stepGroup, stepTile, visibleWidgets,
  type Arrangement, type MoveResult,
} from './arrange'
import { dashboardKey, tileSize } from './model'

/*
 * Arrange mode („Подреди“) for the monitoring dashboard. It reuses the provider pages' DeviceCardOrder technique — a grip button
 * with pointer capture and `elementFromPoint` hit-testing, so mouse, touch and pen work alike without a drag-and-drop library — and
 * adds what the dashboard grid needs: tiles move within and between widgets (and so between groups), whole groups move by their
 * heading, a marker shows the gap a drop lands in, and the keyboard lifts (Space/Enter), moves (arrows), drops (Enter) or cancels
 * (Esc). Each drop saves the whole layout through the existing dashboard API, optimistically; a failure restores the previous
 * order. Outside the mode the dashboard renders no grips, so nothing can be dragged by accident.
 */

type Commit = (groups: DashboardGroup[]) => void
type Kind = 'tile' | 'group'
type Drop = { kind: 'tile'; widget: string; gap: number } | { kind: 'group'; gap: number }
type Session = { busy: boolean; canUndo: boolean; changed: boolean; finished: boolean }

const orderKey = (property: number) => ['property', property, 'dashboard-order'] as const

function saveError(error: unknown) {
  if (error instanceof ApiError && error.status === 409)
    return 'Някой друг е променил таблото междувременно. Подредбата е върната; опитай пак.'
  if (error instanceof ApiError && error.detail) return `Подредбата не беше записана: ${error.detail} Върната е предишната подредба.`
  return 'Подредбата не беше записана. Върната е предишната подредба.'
}

/**
 * The Arrange session of one property's dashboard: saving (optimistic, rolled back on failure), Undo of the last change, and the
 * order from before the mode, offered again after Done. `notify` shows errors and refusals.
 */
export function useDashboardArrange(property: number, notify: (text: string, tone: 'error' | 'info') => void) {
  const client = useQueryClient()
  const key = dashboardKey(property)
  const [active, setActive] = useState(false)
  const [initial, setInitial] = useState<Arrangement | null>(null)
  const [history, setHistory] = useState<Arrangement[]>([])
  const [finished, setFinished] = useState(false)
  const saving = useIsMutating({ mutationKey: orderKey(property) }) > 0
  const mutation = useMutation({
    mutationKey: orderKey(property),
    mutationFn: async (groups: DashboardGroup[]) => {
      const revision = client.getQueryData<DashboardSnapshot>(key)?.revision
      if (!revision) throw new Error('The dashboard is not loaded.')
      await api.saveDashboard(property, revision, groups)
    },
    onMutate: async groups => {
      await client.cancelQueries({ queryKey: key, exact: true })
      const previous = client.getQueryData<DashboardSnapshot>(key)
      if (previous) client.setQueryData<DashboardSnapshot>(key, { ...previous, groups })
      return { previous }
    },
    onError: (error, _groups, context) => {
      if (context?.previous) client.setQueryData(key, context.previous)
      notify(saveError(error), 'error')
    },
    // A save changes the revision, so the next move must wait for the refetch; isPending stays true until it finishes.
    onSettled: () => client.invalidateQueries({ queryKey: key, exact: true }),
  })
  const current = () => client.getQueryData<DashboardSnapshot>(key)?.groups

  function save(groups: DashboardGroup[], after?: { success?: () => void; error?: () => void }) {
    const before = current()
    if (!before || saving || mutation.isPending || sameArrangement(before, groups)) return false
    mutation.mutate(groups, { onSuccess: after?.success, onError: after?.error })
    return true
  }
  const commit: Commit = groups => {
    const before = current()
    if (!before) return
    const previous = arrangementOf(before)
    if (save(groups, { error: () => setHistory(items => items.at(-1) === previous ? items.slice(0, -1) : items) }))
      setHistory(items => [...items, previous])
  }
  function undo() {
    const before = current()
    const last = history.at(-1)
    if (!before || !last || saving || mutation.isPending) return
    setHistory(items => items.slice(0, -1))
    // An undo that would change nothing (the order is already back) only drops the entry.
    save(applyArrangement(before, last), { error: () => setHistory(items => [...items, last]) })
  }
  function revert() {
    const before = current()
    if (!before || !initial) return
    save(applyArrangement(before, initial), { success: () => { setHistory([]); setFinished(false) } })
  }
  function start() {
    const groups = current()
    if (!groups) return
    setInitial(arrangementOf(groups))
    setHistory([])
    setFinished(false)
    setActive(true)
  }
  function done() {
    const groups = current()
    setActive(false)
    setFinished(!!groups && !!initial && JSON.stringify(arrangementOf(groups)) !== JSON.stringify(initial))
  }
  const groups = current()
  const session: Session = {
    busy: saving || mutation.isPending, canUndo: history.length > 0, finished,
    changed: !!groups && !!initial && JSON.stringify(arrangementOf(groups)) !== JSON.stringify(initial),
  }
  return { active, start, done, undo, revert, commit, dismiss: () => setFinished(false), ...session }
}

function tileLabel(value: DashboardValue, sources: ReadonlyMap<string, DashboardSource>) {
  const source = sources.get(value.sourceKey) ?? sources.get(value.parts?.[0]?.sourceKey ?? '')
  return value.label || (source ? metricLabels[source.metric] : 'плочка')
}

/** The dashboard grid in Arrange mode: the same tiles (live values, no navigation) with grips, menus and drop markers. */
export function ArrangeGroups({ groups, sources, property, now, mode, busy, commit, refuse }: {
  groups: DashboardGroup[]; sources: ReadonlyMap<string, DashboardSource>; property: Property; now: number
  mode: 'compact' | 'detailed'; busy: boolean; commit: Commit; refuse: (message: string) => void
}) {
  const [lifted, setLifted] = useState<{ kind: Kind; id: string; draft: DashboardGroup[] } | null>(null)
  const [drop, setDrop] = useState<Drop>()
  const [dragging, setDragging] = useState<string>()
  const [announcement, setAnnouncement] = useState('')
  const drag = useRef<{ kind: Kind; id: string; pointer: number; drop?: Drop }>(null)
  const grid = useRef<HTMLDivElement>(null)
  const shown = lifted?.draft ?? groups
  const visible = shown.filter(group => !group.hidden)
  const widgets = visibleWidgets(shown)
  const tiles = widgets.flatMap(widget => widget.values)
  const labelOf = (kind: Kind, id: string) => kind === 'group'
    ? shown.find(group => group.id === id)?.title ?? 'групата'
    : (value => value ? tileLabel(value, sources) : 'плочката')(tiles.find(value => value.id === id))

  // A move between groups re-mounts the tile under another section; keep the keyboard focus on the lifted grip.
  useEffect(() => {
    if (!lifted) return
    const handle = grid.current?.querySelector<HTMLElement>(`[data-handle="${lifted.kind}:${lifted.id}"]`)
    if (handle && document.activeElement !== handle) handle.focus()
  }, [lifted])

  function apply(kind: Kind, id: string, result: MoveResult) {
    if ('error' in result) { refuse(result.error); setAnnouncement(result.error); return }
    if (result.groups === groups) return
    const text = `Преместено: ${labelOf(kind, id)}.`
    setAnnouncement(text)
    commit(result.groups)
  }
  function step(kind: Kind, id: string, direction: -1 | 1, across = false) {
    if (busy) return
    apply(kind, id, kind === 'group' ? { groups: stepGroup(groups, id, direction) }
      : across ? jumpTile(groups, id, direction) : stepTile(groups, id, direction))
  }

  function dropAt(kind: Kind, x: number, y: number): Drop | undefined {
    const element = document.elementFromPoint(x, y)
    if (!element || !grid.current?.contains(element)) return undefined
    if (kind === 'group') {
      if (element.closest('[data-arrange-end]')) return { kind, gap: visible.length }
      const section = element.closest<HTMLElement>('[data-arrange-section]')
      const index = visible.findIndex(group => group.id === section?.dataset.arrangeSection)
      if (!section || index < 0) return undefined
      const rects = [...section.children].map(child => child.getBoundingClientRect())
      const middle = (Math.min(...rects.map(rect => rect.top)) + Math.max(...rects.map(rect => rect.bottom))) / 2
      return { kind, gap: y < middle ? index : index + 1 }
    }
    const cell = element.closest<HTMLElement>('[data-arrange-tile]')
    if (cell?.dataset.widget) {
      const rect = cell.getBoundingClientRect()
      const index = Number(cell.dataset.index)
      return { kind, widget: cell.dataset.widget, gap: x < rect.left + rect.width / 2 ? index : index + 1 }
    }
    const heading = element.closest<HTMLElement>('[data-arrange-widget]')
    if (heading?.dataset.arrangeWidget) return { kind, widget: heading.dataset.arrangeWidget, gap: 0 }
    const group = element.closest<HTMLElement>('[data-arrange-section]')
    const first = visible.find(item => item.id === group?.dataset.arrangeSection)?.widgets[0]
    return first ? { kind, widget: first.id, gap: 0 } : undefined
  }
  /** A drop that would leave the item where it is shows no marker. */
  function effective(target: Drop | undefined, id: string): Drop | undefined {
    if (!target) return undefined
    if (target.kind === 'group') {
      const from = visible.findIndex(group => group.id === id)
      return target.gap === from || target.gap === from + 1 ? undefined : target
    }
    const widget = widgets.find(item => item.id === target.widget)
    const from = widget?.values.findIndex(value => value.id === id) ?? -1
    return from >= 0 && (target.gap === from || target.gap === from + 1) ? undefined : target
  }
  function endDrag() {
    drag.current = null
    setDrop(undefined)
    setDragging(undefined)
  }
  const pointer = (kind: Kind, id: string) => ({
    onPointerDown: (event: PointerEvent<HTMLButtonElement>) => {
      if (busy || lifted || event.button !== 0 || !event.isPrimary) return
      drag.current = { kind, id, pointer: event.pointerId }
      event.currentTarget.setPointerCapture(event.pointerId)
      setDragging(id)
    },
    onPointerMove: (event: PointerEvent<HTMLButtonElement>) => {
      if (drag.current?.pointer !== event.pointerId) return
      const target = effective(dropAt(kind, event.clientX, event.clientY), id)
      drag.current.drop = target
      setDrop(target)
    },
    onPointerUp: (event: PointerEvent<HTMLButtonElement>) => {
      if (drag.current?.pointer !== event.pointerId) return
      const target = effective(dropAt(kind, event.clientX, event.clientY) ?? drag.current.drop, id)
      endDrag()
      if (!target) return
      apply(kind, id, target.kind === 'group' ? { groups: moveGroup(groups, id, target.gap) } : moveTile(groups, id, target.widget, target.gap))
    },
    onPointerCancel: endDrag,
    onLostPointerCapture: endDrag,
  })
  const keyboard = (kind: Kind, id: string) => (event: KeyboardEvent<HTMLButtonElement>) => {
    const name = labelOf(kind, id)
    if (lifted?.id !== id) {
      if (event.key !== ' ' && event.key !== 'Enter') return
      event.preventDefault()
      if (busy || drag.current) return
      setLifted({ kind, id, draft: groups })
      setAnnouncement(`Взето: ${name}. Стрелките местят, Enter пуска, Esc отказва.`)
      return
    }
    if (event.key === 'Escape') {
      event.preventDefault()
      setLifted(null)
      setAnnouncement(`Отказано. ${name} остава на мястото си.`)
    } else if (event.key === 'Enter' || event.key === ' ') {
      event.preventDefault()
      const draft = lifted.draft
      setLifted(null)
      if (sameArrangement(draft, groups)) setAnnouncement(`Пуснато: ${name}, без промяна.`)
      else apply(kind, id, { groups: applyArrangement(groups, arrangementOf(draft)) })
    } else {
      const direction = event.key === 'ArrowUp' || event.key === 'ArrowLeft' ? -1
        : event.key === 'ArrowDown' || event.key === 'ArrowRight' ? 1 : 0
      if (!direction) return
      event.preventDefault()
      const result: MoveResult = kind === 'group' ? { groups: stepGroup(lifted.draft, id, direction) } : stepTile(lifted.draft, id, direction)
      if ('error' in result) { setAnnouncement(result.error); return }
      setLifted({ ...lifted, draft: result.groups })
      setAnnouncement(`${name}: позиция ${positionOf(kind, id, result.groups)}.`)
    }
  }
  function positionOf(kind: Kind, id: string, layout: DashboardGroup[]) {
    if (kind === 'group') {
      const list = layout.filter(group => !group.hidden)
      return `${list.findIndex(group => group.id === id) + 1} от ${list.length}`
    }
    const owner = visibleWidgets(layout).find(widget => widget.values.some(value => value.id === id))
    return owner ? `${owner.values.findIndex(value => value.id === id) + 1} от ${owner.values.length} в „${owner.title}“` : ''
  }
  const handle = (kind: Kind, id: string, name: string) => <button type="button" className="order-handle dash-arrange-handle"
    data-handle={`${kind}:${id}`} aria-label={`Премести ${name}`} aria-disabled={busy || undefined}
    aria-pressed={lifted?.id === id} aria-keyshortcuts="Space Enter ArrowUp ArrowDown ArrowLeft ArrowRight Escape"
    title="Влачи, или Space/Enter, стрелки и Enter (Esc отказва)" onKeyDown={keyboard(kind, id)} {...pointer(kind, id)}>
    <GripVertical size={17} aria-hidden />
  </button>

  const tileDrop = drop?.kind === 'tile' ? drop : undefined
  const groupDrop = drop?.kind === 'group' ? drop : undefined
  const firstTile = tiles[0]?.id
  const lastTile = tiles.at(-1)?.id
  return <div className="dash-container"><div className="dash-grid" data-mode={mode} data-arranging ref={grid}>
    {visible.map((group, groupIndex) => <section key={group.id} className="dash-section" aria-labelledby={`group-${group.id}`}
      data-arrange-section={group.id}>
      <div className="dash-heading dash-arrange-heading" data-arrange-group={group.id}
        data-drop={groupDrop?.gap === groupIndex ? 'before' : undefined} data-lifted={lifted?.id === group.id || undefined}
        data-dragging={dragging === group.id || undefined}>
        {handle('group', group.id, `групата ${group.title}`)}
        <h2 id={`group-${group.id}`} className="dash-group-heading">{group.title}</h2>
        <ActionMenu label={`Местене на групата ${group.title}`} items={[
          { label: '↑ Премести групата нагоре', disabled: busy || groupIndex === 0, onSelect: () => step('group', group.id, -1) },
          { label: '↓ Премести групата надолу', disabled: busy || groupIndex === visible.length - 1, onSelect: () => step('group', group.id, 1) },
        ]} />
      </div>
      {group.widgets.length ? group.widgets.map(widget => <Fragment key={widget.id}>
        <h3 className="dash-heading dash-widget-heading" data-arrange-widget={widget.id}>{widget.title}</h3>
        {widget.values.map((value, index) => {
          const name = tileLabel(value, sources)
          const widgetIndex = widgets.indexOf(widget)
          const marker = tileDrop?.widget === widget.id
            ? tileDrop.gap === index ? 'before' : tileDrop.gap === widget.values.length && index === widget.values.length - 1 ? 'after' : undefined
            : undefined
          return <div key={value.id} className="dash-arrange-cell" data-size={tileSize(value)} data-arrange-tile={value.id}
            data-widget={widget.id} data-index={index} data-drop={marker} data-lifted={lifted?.id === value.id || undefined}
            data-dragging={dragging === value.id || undefined}>
            <DashboardTile value={value} sources={sources} now={now} timeZone={property.timeZone} propertyId={property.id}
              detailed={mode === 'detailed'} preview />
            <div className="dash-arrange-tools">
              {handle('tile', value.id, name)}
              <ActionMenu label={`Местене на ${name}`} items={[
                { label: '← Назад', disabled: busy || value.id === firstTile, onSelect: () => step('tile', value.id, -1) },
                { label: '→ Напред', disabled: busy || value.id === lastTile, onSelect: () => step('tile', value.id, 1) },
                { label: '↑ В предишния уиджет', disabled: busy || widgetIndex === 0, onSelect: () => step('tile', value.id, -1, true) },
                { label: '↓ В следващия уиджет', disabled: busy || widgetIndex === widgets.length - 1,
                  onSelect: () => step('tile', value.id, 1, true) },
              ]} />
            </div>
          </div>
        })}
      </Fragment>) : <p className="muted dash-heading">This group has no widgets.</p>}
    </section>)}
    <div className="dash-heading dash-arrange-end" data-arrange-end data-drop={groupDrop?.gap === visible.length ? 'before' : undefined}
      aria-hidden />
    {announcement && <span className="sr-only" role="status">{announcement}</span>}
  </div></div>
}

/** Header actions while arranging. */
export function ArrangeActions({ session }: { session: ReturnType<typeof useDashboardArrange> }) {
  return <>
    <Button variant="outline" type="button" disabled={!session.canUndo || session.busy} onClick={session.undo}>
      <Undo2 size={16} />Отмени</Button>
    <Button variant="outline" type="button" disabled={!session.changed || session.busy} onClick={session.revert}>
      <RotateCcw size={16} />Върни подредбата от преди режима</Button>
    <Button type="button" onClick={session.done}><Check size={16} />Готово</Button>
  </>
}
