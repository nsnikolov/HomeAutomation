import { useCallback, useEffect, useRef, useState } from 'react'
import { X } from 'lucide-react'

export type ToastTone = 'success' | 'error' | 'info'
type Message = { id: number; text: string; tone: ToastTone }

/** Short feedback that disappears by itself; errors stay until dismissed or replaced. Returns the element to render and `show`. */
export function useToast(duration = 4000) {
  const [message, setMessage] = useState<Message | null>(null)
  const counter = useRef(0)
  const show = useCallback((text: string, tone: ToastTone = 'success') => setMessage({ id: ++counter.current, text, tone }), [])
  const dismiss = useCallback(() => setMessage(null), [])
  useEffect(() => {
    if (!message || message.tone === 'error') return
    const timer = setTimeout(() => setMessage(current => current?.id === message.id ? null : current), duration)
    return () => clearTimeout(timer)
  }, [message, duration])
  return { show, dismiss, element: <Toast message={message} onDismiss={dismiss} /> }
}

export function Toast({ message, onDismiss }: { message: Message | null; onDismiss: () => void }) {
  if (!message) return null
  return <div className="toast" data-tone={message.tone} role={message.tone === 'error' ? 'alert' : 'status'}>
    <span>{message.text}</span>
    <button type="button" className="toast-close" aria-label="Затвори" onClick={onDismiss}><X size={16} aria-hidden /></button>
  </div>
}
