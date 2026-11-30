import { useEffect, useId, useRef, type KeyboardEvent, type ReactNode } from 'react'
import { X } from 'lucide-react'

/**
 * A plain modal in the ConfirmDialog style for read-only content: it traps focus, closes on Escape or the close button,
 * focuses the close button first and restores focus to the opener.
 */
export function Modal({ open, title, onClose, wide = false, children }: {
  open: boolean; title: string; onClose: () => void; wide?: boolean; children: ReactNode
}) {
  const titleId = useId()
  const panel = useRef<HTMLDivElement>(null)
  useEffect(() => {
    if (!open) return
    const opener = document.activeElement
    panel.current?.querySelector<HTMLElement>('.modal-close')?.focus()
    return () => { if (opener instanceof HTMLElement) opener.focus() }
  }, [open])
  if (!open) return null

  function keyDown(event: KeyboardEvent<HTMLDivElement>) {
    if (event.key === 'Escape') { event.stopPropagation(); onClose(); return }
    if (event.key !== 'Tab' || !panel.current) return
    const focusable = [...panel.current.querySelectorAll<HTMLElement>('button:not(:disabled), summary, a[href], input:not(:disabled), select')]
    if (focusable.length === 0) return
    const first = focusable[0]
    const last = focusable[focusable.length - 1]
    if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus() }
    else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus() }
  }

  return <div className="dialog-backdrop">
    <div ref={panel} className={`dialog card${wide ? ' dialog-wide' : ''}`} role="dialog" aria-modal="true" aria-labelledby={titleId} onKeyDown={keyDown}>
      <div className="modal-head">
        <h2 id={titleId}>{title}</h2>
        <button type="button" className="modal-close" aria-label="Затвори" onClick={onClose}><X size={18} aria-hidden /></button>
      </div>
      {children}
    </div>
  </div>
}
