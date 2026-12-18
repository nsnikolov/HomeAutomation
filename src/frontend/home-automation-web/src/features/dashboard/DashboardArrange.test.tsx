import { webcrypto } from 'node:crypto'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { MemoryRouter } from 'react-router'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from '../../shared/api'
import type { DashboardGroup, DashboardSnapshot, DashboardSource, DashboardValue } from '../../shared/types'
import { Dashboard } from '../Dashboard'
import { applyArrangement, arrangementOf, lastTileMessage, moveGroup, moveTile, stepGroup, stepTile } from './arrange'

const property = { id: 3, name: 'Test property', timeZone: 'Europe/Sofia' }
const source: DashboardSource = {
  key: 'ewelink:fixture:ActivePower', provider: 'ewelink', deviceId: 'fixture', deviceName: 'Heater', metric: 'activePower',
  unit: 'W', channel: null, route: '/properties/3/ewelink',
  reading: { number: 120, flag: null, code: null, observedAt: new Date().toISOString(), provenance: 'serverReceived' },
}
/** A layout saved before tile settings existed: no variant, size or parts on the values. */
const tile = (id: string, extra: Partial<DashboardValue> = {}): DashboardValue => ({ id, sourceKey: source.key, label: id.toUpperCase(), ...extra })
const layout: DashboardGroup[] = [
  { id: 'house', title: 'Къща', hidden: false, collapsed: true, widgets: [
    { id: 'w-house', title: 'Климат', mode: 'compact', navigationSource: null, values: [tile('a'), tile('b', { size: 'wide' }), tile('c')] },
  ] },
  { id: 'hidden', title: 'Скрита', hidden: true, collapsed: true, widgets: [
    { id: 'w-hidden', title: 'Скрит', mode: 'compact', navigationSource: null, values: [tile('h')] },
  ] },
  { id: 'yard', title: 'Двор', hidden: false, collapsed: true, widgets: [
    { id: 'w-yard', title: 'Навън', mode: 'compact', navigationSource: source.key, values: [tile('d')] },
    { id: 'w-pump', title: 'Помпа', mode: 'compact', navigationSource: null, values: [tile('e', { size: 'large' })] },
  ] },
  { id: 'inverter', title: 'Инвертор', hidden: false, collapsed: true, widgets: [] },
]
const ids = (groups: DashboardGroup[]) => groups.map(group => `${group.id}[${group.widgets.map(widget =>
  `${widget.id}:${widget.values.map(value => value.id).join('')}`).join(' ')}]`).join(' ')

beforeEach(() => {
  vi.stubGlobal('crypto', webcrypto)
  localStorage.clear()
})
afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe('dashboard order moves', () => {
  it('moves a tile within its widget and into another group, keeping sizes and navigation valid', () => {
    expect(ids((moveTile(layout, 'a', 'w-house', 3) as { groups: DashboardGroup[] }).groups)).toContain('w-house:bca')
    expect((moveTile(layout, 'a', 'w-house', 1) as { groups: DashboardGroup[] }).groups).toBe(layout)
    const across = (moveTile(layout, 'b', 'w-pump', 0) as { groups: DashboardGroup[] }).groups
    expect(ids(across)).toBe('house[w-house:ac] hidden[w-hidden:h] yard[w-yard:d w-pump:be] inverter[]')
    expect(across[2].widgets[1].values[0]).toEqual(tile('b', { size: 'wide' }))
    expect(moveTile(layout, 'd', 'w-house', 0)).toEqual({ error: lastTileMessage })
    const navigated = (moveTile(across, 'a', 'w-yard', 1) as { groups: DashboardGroup[] }).groups
    expect(navigated[2].widgets[0].navigationSource).toBe(source.key)
    const full = { ...layout[0], widgets: [{ ...layout[0].widgets[0], values: Array.from({ length: 16 }, (_, index) => tile(`x${index}`)) }] }
    const two = { ...layout[2], widgets: [{ ...layout[2].widgets[0], values: [tile('d'), tile('f')] }] }
    expect(moveTile([full, two], 'd', 'w-house', 0)).toEqual({ error: 'Уиджетът вече има 16 плочки.' })
  })

  it('steps tiles across widgets and groups and moves groups around hidden ones', () => {
    const stepped = (stepTile(layout, 'c', 1) as { groups: DashboardGroup[] }).groups
    expect(ids(stepped)).toContain('house[w-house:ab]')
    expect(ids(stepped)).toContain('w-yard:cd')
    expect((stepTile(layout, 'a', -1) as { groups: DashboardGroup[] }).groups).toBe(layout)
    expect(moveGroup(layout, 'yard', 0).map(group => group.id)).toEqual(['yard', 'house', 'hidden', 'inverter'])
    expect(moveGroup(layout, 'house', 3).map(group => group.id)).toEqual(['hidden', 'yard', 'inverter', 'house'])
    expect(stepGroup(layout, 'inverter', -1).map(group => group.id)).toEqual(['house', 'hidden', 'inverter', 'yard'])
    expect(stepGroup(layout, 'house', -1)).toBe(layout)
  })

  it('restores an earlier order without undoing other changes', () => {
    const moved = (moveTile(moveGroup(layout, 'yard', 0), 'a', 'w-pump', 1) as { groups: DashboardGroup[] }).groups
    const renamed = moved.map(group => group.id === 'house' ? { ...group, title: 'Нова къща' } : group)
    const restored = applyArrangement(renamed, arrangementOf(layout))
    expect(ids(restored)).toBe(ids(layout))
    expect(restored[0].title).toBe('Нова къща')
  })
})

function page(initial: DashboardSnapshot = { canEdit: true, revision: 'r0', sources: [source], groups: layout }) {
  let state = initial
  let version = 0
  vi.spyOn(api, 'dashboard').mockImplementation(async () => state)
  const save = vi.spyOn(api, 'saveDashboard').mockImplementation(async (_, revision, groups) => {
    expect(revision).toBe(state.revision)
    state = { ...state, revision: `r${++version}`, groups }
  })
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const view = render(<QueryClientProvider client={client}><MemoryRouter>
    <Dashboard property={property} live={false} email="owner@example.test" />
  </MemoryRouter></QueryClientProvider>)
  return { save, view, get state() { return state } }
}

/** Where each tile is shown: widget by widget, as the dashboard lays them out. */
const placed = () => {
  const cells = Array.from(document.querySelectorAll<HTMLElement>('[data-arrange-tile]'))
  return [...new Set(cells.map(cell => cell.dataset.widget))].map(widget =>
    `${widget}:${cells.filter(cell => cell.dataset.widget === widget).map(cell => cell.dataset.arrangeTile).join('')}`).join(' ')
}
const order = () => Array.from(document.querySelectorAll<HTMLElement>('[data-arrange-tile]')).map(cell => cell.dataset.arrangeTile).join('')
const groupOrder = () => Array.from(document.querySelectorAll<HTMLElement>('[data-arrange-group]')).map(item => item.dataset.arrangeGroup)
const arrange = async () => {
  fireEvent.click(await screen.findByRole('button', { name: /Подреди/ }))
  await screen.findByRole('button', { name: 'Готово' })
}

/** Drags a grip onto an element, with `elementFromPoint` answering the hit test as the browser would. */
function dragOnto(handle: HTMLElement, target: () => Element | null, pointer = { pointerId: 1, button: 0, pointerType: 'touch', isPrimary: true }) {
  Object.defineProperty(handle, 'setPointerCapture', { configurable: true, value: vi.fn() })
  const original = Object.getOwnPropertyDescriptor(document, 'elementFromPoint')
  Object.defineProperty(document, 'elementFromPoint', { configurable: true, value: target })
  try {
    fireEvent.pointerDown(handle, pointer)
    fireEvent.pointerMove(handle, pointer)
    fireEvent.pointerUp(handle, pointer)
  } finally {
    if (original) Object.defineProperty(document, 'elementFromPoint', original)
    else Reflect.deleteProperty(document, 'elementFromPoint')
  }
}

describe('dashboard Arrange mode', () => {
  it('loads an old layout in the same order, and nothing can be dragged outside Arrange mode', async () => {
    const { save } = page()
    await screen.findByRole('heading', { name: 'Навън' })
    expect(Array.from(document.querySelectorAll('.dash-tile-label')).map(label => label.textContent)).toEqual(['A', 'B', 'C', 'D', 'E'])
    expect(screen.queryByRole('button', { name: /^Премести/ })).not.toBeInTheDocument()
    expect(document.querySelector('[data-arrange-tile], .dash-arrange-handle')).toBeNull()
    expect(screen.getAllByRole('link').length).toBe(5)
    const tile = document.querySelector<HTMLElement>('.dash-tile')!
    fireEvent.pointerDown(tile, { pointerId: 1, button: 0, isPrimary: true })
    fireEvent.pointerUp(tile, { pointerId: 1, button: 0, isPrimary: true })
    fireEvent.keyDown(tile, { key: ' ' })
    expect(save).not.toHaveBeenCalled()

    await arrange()
    expect(order()).toBe('abcde')
    expect(groupOrder()).toEqual(['house', 'yard', 'inverter'])
    expect(document.querySelector('[data-arrange-tile="b"]')).toHaveAttribute('data-size', 'wide')
    expect(document.querySelector('[data-arrange-tile="e"]')).toHaveAttribute('data-size', 'large')
    expect(screen.queryAllByRole('link')).toHaveLength(0)
    expect(screen.getByText('120 W', { selector: '[data-arrange-tile="a"] *' })).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: /Configure dashboard/ })).not.toBeInTheDocument()
  })

  it('drags a tile within its group and into another group, saving the full order optimistically', async () => {
    const harness = page()
    await arrange()
    let resolve!: () => void
    harness.save.mockImplementationOnce(() => new Promise<void>(done => { resolve = done }))
    dragOnto(screen.getByRole('button', { name: 'Премести A' }), () => document.querySelector('[data-arrange-tile="c"] .dash-tile-value'))
    await waitFor(() => expect(order()).toBe('bcade'))
    await waitFor(() => expect(harness.save).toHaveBeenCalledTimes(1))
    const [id, revision, saved] = harness.save.mock.calls[0]
    expect([id, revision]).toEqual([3, 'r0'])
    expect(ids(saved)).toBe('house[w-house:bca] hidden[w-hidden:h] yard[w-yard:d w-pump:e] inverter[]')
    expect(saved[0].widgets[0].values[2]).toBe(layout[0].widgets[0].values[0])
    expect(screen.getByRole('button', { name: 'Премести B' })).toHaveAttribute('aria-disabled', 'true')
    await act(async () => { resolve() })
    await waitFor(() => expect(screen.getByRole('button', { name: 'Премести B' })).not.toHaveAttribute('aria-disabled'))
  })

  it('moves tiles between groups and whole groups by their heading, and every drop sends the right order', async () => {
    const harness = page()
    await arrange()
    dragOnto(screen.getByRole('button', { name: 'Премести B' }), () => document.querySelector('[data-arrange-tile="e"]'))
    await waitFor(() => expect(ids(harness.state.groups)).toBe('house[w-house:ac] hidden[w-hidden:h] yard[w-yard:d w-pump:eb] inverter[]'))
    expect(document.querySelector('[data-arrange-tile="b"]')).toHaveAttribute('data-size', 'wide')
    await waitFor(() => expect(screen.getByRole('button', { name: 'Премести групата Къща' })).not.toHaveAttribute('aria-disabled'))

    dragOnto(screen.getByRole('button', { name: 'Премести групата Къща' }),
      () => document.querySelector('[data-arrange-tile="d"]'))
    await waitFor(() => expect(harness.state.groups.map(group => group.id)).toEqual(['hidden', 'yard', 'house', 'inverter']))
    expect(groupOrder()).toEqual(['yard', 'house', 'inverter'])
    expect(harness.save).toHaveBeenCalledTimes(2)
    expect(harness.save.mock.calls[1][1]).toBe('r1')
  })

  it('puts the tile back and shows the error when the server refuses the order', async () => {
    const harness = page()
    await arrange()
    harness.save.mockRejectedValueOnce(new ApiError(409, 'Conflict'))
    dragOnto(screen.getByRole('button', { name: 'Премести A' }), () => document.querySelector('[data-arrange-tile="c"]'))
    expect(await screen.findByRole('alert')).toHaveTextContent('Някой друг е променил таблото')
    await waitFor(() => expect(order()).toBe('abcde'))
    expect(screen.getByRole('button', { name: 'Отмени' })).toBeDisabled()

    dragOnto(screen.getByRole('button', { name: 'Премести D' }), () => document.querySelector('[data-arrange-tile="a"]'))
    await waitFor(() => expect(screen.getAllByText(lastTileMessage).length).toBeGreaterThan(0))
    expect(harness.save).toHaveBeenCalledTimes(1)
  })

  it('undoes the last change, and restores the order from before the mode after Done', async () => {
    const harness = page()
    await arrange()
    const settled = () => waitFor(() => expect(screen.getByRole('button', { name: 'Премести A' })).not.toHaveAttribute('aria-disabled'))
    fireEvent.click(screen.getByRole('button', { name: 'Местене на A' }))
    fireEvent.click(screen.getByRole('menuitem', { name: '→ Напред' }))
    await waitFor(() => expect(ids(harness.state.groups)).toContain('w-house:bac'))
    await settled()
    fireEvent.click(screen.getByRole('button', { name: 'Местене на групата Инвертор' }))
    fireEvent.click(screen.getByRole('menuitem', { name: '↑ Премести групата нагоре' }))
    await waitFor(() => expect(harness.state.groups.map(group => group.id)).toEqual(['house', 'hidden', 'inverter', 'yard']))
    await settled()

    fireEvent.click(screen.getByRole('button', { name: 'Отмени' }))
    await waitFor(() => expect(harness.state.groups.map(group => group.id)).toEqual(['house', 'hidden', 'yard', 'inverter']))
    expect(ids(harness.state.groups)).toContain('w-house:bac')
    await settled()

    fireEvent.click(screen.getByRole('button', { name: 'Готово' }))
    const offer = (await screen.findByText('Новата подредба е запазена.')).closest('p')!
    expect(screen.queryByRole('button', { name: 'Премести A' })).not.toBeInTheDocument()
    fireEvent.click(within(offer).getByRole('button', { name: 'Върни подредбата от преди режима' }))
    await waitFor(() => expect(ids(harness.state.groups)).toBe(ids(layout)))
    await waitFor(() => expect(screen.queryByText('Новата подредба е запазена.')).not.toBeInTheDocument())
    expect(harness.save).toHaveBeenCalledTimes(4)
  })

  it('lifts with Space, moves with the arrows, drops with Enter and cancels with Esc', async () => {
    const harness = page()
    await arrange()
    const grip = () => screen.getByRole('button', { name: 'Премести C' })
    grip().focus()
    fireEvent.keyDown(grip(), { key: 'ArrowRight' })
    expect(order()).toBe('abcde')
    fireEvent.keyDown(grip(), { key: ' ' })
    expect(grip()).toHaveAttribute('aria-pressed', 'true')
    fireEvent.keyDown(grip(), { key: 'ArrowRight' })
    expect(placed()).toBe('w-house:ab w-yard:cd w-pump:e')
    await waitFor(() => expect(grip()).toHaveFocus())
    fireEvent.keyDown(grip(), { key: 'ArrowLeft' })
    expect(placed()).toBe('w-house:abc w-yard:d w-pump:e')
    fireEvent.keyDown(grip(), { key: 'ArrowUp' })
    expect(placed()).toBe('w-house:acb w-yard:d w-pump:e')
    fireEvent.keyDown(grip(), { key: 'Escape' })
    expect(placed()).toBe('w-house:abc w-yard:d w-pump:e')
    expect(grip()).toHaveAttribute('aria-pressed', 'false')
    expect(harness.save).not.toHaveBeenCalled()

    fireEvent.keyDown(grip(), { key: 'Enter' })
    fireEvent.keyDown(grip(), { key: 'ArrowDown' })
    fireEvent.keyDown(grip(), { key: 'ArrowDown' })
    expect(placed()).toBe('w-house:ab w-yard:dc w-pump:e')
    expect(harness.save).not.toHaveBeenCalled()
    fireEvent.keyDown(grip(), { key: 'Enter' })
    await waitFor(() => expect(harness.save).toHaveBeenCalledTimes(1))
    expect(ids(harness.save.mock.calls[0][2])).toBe('house[w-house:ab] hidden[w-hidden:h] yard[w-yard:dc w-pump:e] inverter[]')
    expect(grip()).toHaveAttribute('aria-pressed', 'false')

    await waitFor(() => expect(screen.getByRole('button', { name: 'Премести групата Двор' })).not.toHaveAttribute('aria-disabled'))
    const group = screen.getByRole('button', { name: 'Премести групата Двор' })
    fireEvent.keyDown(group, { key: 'Enter' })
    fireEvent.keyDown(screen.getByRole('button', { name: 'Премести групата Двор' }), { key: 'ArrowUp' })
    expect(groupOrder()).toEqual(['yard', 'house', 'inverter'])
    fireEvent.keyDown(screen.getByRole('button', { name: 'Премести групата Двор' }), { key: 'Enter' })
    await waitFor(() => expect(harness.state.groups.map(item => item.id)).toEqual(['yard', 'house', 'hidden', 'inverter']))
  })
})
