import { useEffect, useState, type ComponentProps } from 'react'
import { displayLocalValue, parseDisplayDate, parseDisplayDateTime } from './dates'
import { Input } from './ui'

/**
 * A date field shown as дд.мм.гггг (or дд.мм.гггг чч:мм with `withTime`) in every browser. The value is the wall-clock ISO form
 * (“2026-11-30” or “2026-11-30T13:35”); `onChange` gets that form, or '' when cleared, and nothing while the text is incomplete.
 */
export function DateInput({ value, onChange, withTime = false, ...props }: Omit<ComponentProps<'input'>, 'value' | 'onChange' | 'type'> & {
  value: string; onChange: (value: string) => void; withTime?: boolean
}) {
  const [text, setText] = useState(() => displayLocalValue(value))
  const [invalid, setInvalid] = useState(false)
  useEffect(() => {
    // Follow outside changes (a reset or preset) without overwriting text the user is still typing.
    setText(current => {
      const parsed = withTime ? parseDisplayDateTime(current) : parseDisplayDate(current)
      return (parsed ?? '') === value || (parsed === null && current.trim() !== '' && value === '') ? current : displayLocalValue(value)
    })
  }, [value, withTime])
  const format = withTime ? 'дд.мм.гггг чч:мм' : 'дд.мм.гггг'
  return <Input {...props} type="text" inputMode="numeric" autoComplete="off" value={text} aria-invalid={invalid || undefined}
    placeholder={format} title={format}
    onChange={event => {
      const next = event.target.value
      setText(next)
      if (!next.trim()) { setInvalid(false); onChange(''); return }
      const parsed = withTime ? parseDisplayDateTime(next) : parseDisplayDate(next)
      setInvalid(parsed === null)
      if (parsed !== null) onChange(parsed)
    }} />
}
