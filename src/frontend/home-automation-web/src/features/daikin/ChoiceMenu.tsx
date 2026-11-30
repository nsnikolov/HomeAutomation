import { useEffect, useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { Check, ChevronDown } from 'lucide-react'
import { Spinner } from './icons'

export type Choice = { value: string; label: string; icon: ReactNode }

/**
 * A button that shows the current value and opens a single-choice menu. Nothing is sent on opening or on
 * moving focus; only activating a different item calls `onSelect`. Arrow keys, Home/End, Enter/Space and Esc work.
 */
export function ChoiceMenu({ label, current, selected, choices, disabled, busy, title, onSelect }: {
  label: string; current: { label: string; icon: ReactNode }; selected: string | null; choices: Choice[]
  disabled: boolean; busy: boolean; title?: string; onSelect: (value: string) => void
}) {
  const [open, setOpen] = useState(false)
  const menuId = useId()
  const root = useRef<HTMLDivElement>(null)
  const trigger = useRef<HTMLButtonElement>(null)
  const isOpen = open && !disabled

  useEffect(() => {
    if (!isOpen) return
    const items = root.current?.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]')
    const checked = root.current?.querySelector<HTMLButtonElement>('[role="menuitemradio"][aria-checked="true"]')
    ;(checked ?? items?.[0])?.focus()
    const outside = (event: MouseEvent) => { if (!root.current?.contains(event.target as Node)) setOpen(false) }
    document.addEventListener('mousedown', outside)
    return () => document.removeEventListener('mousedown', outside)
  }, [isOpen])

  function close(focus = true) {
    setOpen(false)
    if (focus) trigger.current?.focus()
  }

  function keyDown(event: KeyboardEvent<HTMLDivElement>) {
    if (!isOpen) {
      if ((event.key === 'ArrowDown' || event.key === 'ArrowUp') && event.target === trigger.current && !disabled) {
        event.preventDefault()
        setOpen(true)
      }
      return
    }
    if (event.key === 'Escape') { event.preventDefault(); close(); return }
    if (event.key === 'Tab') { close(false); return }
    const items = [...(root.current?.querySelectorAll<HTMLButtonElement>('[role="menuitemradio"]') ?? [])]
    const index = items.indexOf(document.activeElement as HTMLButtonElement)
    const next = event.key === 'ArrowDown' ? (index + 1) % items.length : event.key === 'ArrowUp' ? (index - 1 + items.length) % items.length
      : event.key === 'Home' ? 0 : event.key === 'End' ? items.length - 1 : -1
    if (next < 0) return
    event.preventDefault()
    items[next]?.focus()
  }

  return <div className="daikin-menu" ref={root} onKeyDown={keyDown}>
    <button ref={trigger} type="button" className="daikin-menu-trigger" aria-haspopup="menu" aria-expanded={isOpen}
      aria-controls={isOpen ? menuId : undefined} aria-label={`${label}: ${current.label}`} aria-busy={busy || undefined}
      title={title} disabled={disabled} onClick={() => setOpen(!open)}>
      {busy ? <Spinner /> : current.icon}<span>{current.label}</span><ChevronDown size={15} aria-hidden />
    </button>
    {isOpen && <ul id={menuId} role="menu" aria-label={label} className="daikin-menu-list">
      {choices.map(choice => <li key={choice.value} role="none">
        <button type="button" role="menuitemradio" aria-checked={choice.value === selected}
          onClick={() => {
            close()
            if (choice.value !== selected) onSelect(choice.value)
          }}>
          {choice.icon}<span>{choice.label}</span>{choice.value === selected && <Check size={15} aria-hidden className="daikin-menu-check" />}
        </button>
      </li>)}
    </ul>}
  </div>
}
