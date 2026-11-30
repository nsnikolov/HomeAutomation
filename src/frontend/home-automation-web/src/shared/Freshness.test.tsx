import { fireEvent, render, screen } from '@testing-library/react'
import { act, useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { DateInput } from './DateInput'
import { FreshnessChip, StatusDot } from './Freshness'
import { PageHeader, SyncLine } from './PageHeader'
import { useToast } from './Toast'
import { useViewMode, ViewToggle } from './ViewToggle'

const sofia = 'Europe/Sofia'
afterEach(() => { vi.useRealTimers(); localStorage.clear() })

describe('StatusDot', () => {
  it('names the state, the model and the last data time in local time', () => {
    render(<>
      <StatusDot tone="ok" model="dx23" at="2026-11-29T11:35:00Z" timeZone={sofia} />
      <StatusDot tone="stale" at="2026-11-29T11:35:00Z" timeZone={sofia} />
      <StatusDot tone="offline" at={null} timeZone={sofia} />
    </>)
    const ok = screen.getByRole('img', { name: /^Онлайн, пресни данни/ })
    expect(ok).toHaveAttribute('data-tone', 'ok')
    expect(ok.title).toBe('Онлайн, пресни данни · dx23 · Последни данни: 29.11.2026, 13:35')
    expect(screen.getByRole('img', { name: /^Остарели данни/ })).toHaveAttribute('data-tone', 'stale')
    expect(screen.getByRole('img', { name: 'Офлайн · Последни данни: —' })).toHaveAttribute('data-tone', 'offline')
  })
})

describe('FreshnessChip', () => {
  it('shows the age in yellow with the source and full local time in its tooltip', () => {
    render(<FreshnessChip at="2026-11-30T09:30:00Z" now={Date.parse('2026-11-30T12:00:00Z')} timeZone={sofia} source="Growatt master" />)
    const chip = screen.getByText('преди 2 ч')
    expect(chip).toHaveAttribute('data-tone', 'warn')
    expect(chip.title).toBe('Growatt master · Последни данни 30.11.2026, 11:30')
    expect(chip.title).not.toMatch(/UTC|GMT|09:30/)
  })

  it('renders nothing without a valid time', () => {
    const { container } = render(<><FreshnessChip at={null} timeZone={sofia} /><FreshnessChip at="nope" timeZone={sofia} /></>)
    expect(container).toBeEmptyDOMElement()
  })
})

describe('PageHeader and SyncLine', () => {
  it('renders title, summary, sync line with the partial chip, view toggle and actions', () => {
    vi.useFakeTimers({ toFake: ['Date'], now: new Date('2026-11-30T12:00:00Z') })
    render(<PageHeader title="Page" description="About" summary="2 онлайн"
      sync={<SyncLine lastSuccess="2026-11-30T10:26:00Z" nextSync="2026-11-30T10:56:00Z" timeZone={sofia} partial="Some data missing" />}
      view={<ViewToggle value="compact" onChange={() => {}} />} actions={<button type="button">Refresh</button>} />)
    expect(screen.getByRole('heading', { level: 1, name: 'Page' })).toBeInTheDocument()
    expect(screen.getByText('2 онлайн')).toHaveClass('daikin-summary')
    expect(screen.getByText(/^Синхронизирано 12:26 · следваща 12:56/)).toBeInTheDocument()
    expect(screen.getByText('Частични данни')).toHaveAttribute('title', 'Some data missing')
    expect(screen.getByRole('button', { name: 'Компактно' })).toHaveAttribute('aria-pressed', 'true')
    expect(screen.getByRole('button', { name: 'Refresh' })).toBeInTheDocument()
  })
})

describe('ViewToggle', () => {
  function Page() {
    const [view, setView] = useViewMode('test-view')
    return <ViewToggle value={view} onChange={setView} />
  }

  it('keeps the choice per page in localStorage', () => {
    const first = render(<Page />)
    fireEvent.click(screen.getByRole('button', { name: 'Подробно' }))
    expect(localStorage.getItem('test-view')).toBe('detailed')
    first.unmount()
    render(<Page />)
    expect(screen.getByRole('button', { name: 'Подробно' })).toHaveAttribute('aria-pressed', 'true')
  })
})

describe('Toast', () => {
  function Feedback() {
    const toast = useToast(1000)
    return <><button type="button" onClick={() => toast.show('Refresh succeeded.')}>ok</button>
      <button type="button" onClick={() => toast.show('Refresh failed.', 'error')}>fail</button>{toast.element}</>
  }

  it('shows short feedback that disappears, while errors stay until dismissed', () => {
    vi.useFakeTimers()
    render(<Feedback />)
    fireEvent.click(screen.getByRole('button', { name: 'ok' }))
    expect(screen.getByRole('status')).toHaveTextContent('Refresh succeeded.')
    act(() => vi.advanceTimersByTime(1100))
    expect(screen.queryByRole('status')).not.toBeInTheDocument()
    fireEvent.click(screen.getByRole('button', { name: 'fail' }))
    act(() => vi.advanceTimersByTime(5000))
    expect(screen.getByRole('alert')).toHaveTextContent('Refresh failed.')
    fireEvent.click(screen.getByRole('button', { name: 'Затвори' }))
    expect(screen.queryByRole('alert')).not.toBeInTheDocument()
  })
})

describe('DateInput', () => {
  function Field({ initial = '' }: { initial?: string }) {
    const [value, setValue] = useState(initial)
    return <><label>From<DateInput value={value} onChange={setValue} /></label><output>{value || 'empty'}</output></>
  }

  it('shows and accepts дд.мм.гггг and reports the ISO date', () => {
    render(<Field initial="2026-11-03" />)
    const input = screen.getByLabelText('From')
    expect(input).toHaveValue('03.11.2026')
    expect(input).toHaveAttribute('placeholder', 'дд.мм.гггг')
    fireEvent.change(input, { target: { value: '30.11.20' } })
    expect(input).toHaveAttribute('aria-invalid', 'true')
    expect(screen.getByRole('status')).toHaveTextContent('2026-11-03')
    fireEvent.change(input, { target: { value: '30.11.2026' } })
    expect(screen.getByRole('status')).toHaveTextContent('2026-11-30')
    expect(input).not.toHaveAttribute('aria-invalid')
    fireEvent.change(input, { target: { value: '' } })
    expect(screen.getByRole('status')).toHaveTextContent('empty')
  })
})

