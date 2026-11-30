import { useState } from 'react'

export type CardView = 'compact' | 'detailed'
export const cardViewOptions: readonly (readonly [CardView, string])[] = [['compact', 'Компактно'], ['detailed', 'Подробно']]

/** A page-wide choice kept per page in localStorage; the fallback applies when nothing valid is stored or storage is blocked. */
export function useStoredChoice<T extends string>(storageKey: string, allowed: readonly T[], fallback: T) {
  const [value, setValue] = useState<T>(() => {
    try {
      const stored = localStorage.getItem(storageKey)
      return allowed.includes(stored as T) ? stored as T : fallback
    } catch { return fallback }
  })
  function change(next: T) {
    setValue(next)
    try { localStorage.setItem(storageKey, next) } catch { /* the choice still applies to this visit */ }
  }
  return [value, change] as const
}

/** The Компактно | Подробно choice of a page; compact by default. */
export function useViewMode(storageKey: string) {
  return useStoredChoice<CardView>(storageKey, ['compact', 'detailed'], 'compact')
}

/** A segmented button group: Компактно | Подробно unless the page passes its own options and label. */
export function ViewToggle<T extends string = CardView>({ value, onChange, options, label = 'Изглед на картите', title }: {
  value: T | undefined; onChange: (value: T) => void; options?: readonly (readonly [T, string])[]; label?: string; title?: string
}) {
  const choices = options ?? cardViewOptions as unknown as readonly (readonly [T, string])[]
  return <div className="monitor-view-toggle" role="group" aria-label={label} title={title}>
    {choices.map(([option, text]) =>
      <button key={option} type="button" aria-pressed={value === option} onClick={() => onChange(option)}>{text}</button>)}
  </div>
}
