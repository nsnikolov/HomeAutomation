import { useState } from 'react'
import { Copy } from 'lucide-react'
import { api, ApiError } from '../../shared/api'
import type { ActionMenuItem } from '../../shared/ActionMenu'
import { ConfirmDialog } from '../../shared/ConfirmDialog'
import { formatCalendarDate, formatDateTime } from '../../shared/dates'
import { Modal } from '../../shared/Modal'
import type { EwelinkDevice, EwelinkEnergyHistoryProbe } from '../../shared/types'
import { Button } from '../../shared/ui'

export const probeLabel = 'Провери историята (100 дни)'

const kwh = (value: number) => `${new Intl.NumberFormat('en-GB', { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(value)} kWh`

/** Outcomes the server returns with 200: the request went out (or the socket was busy), and this is what came back. */
const outcomes: Record<string, string> = {
  deviceUnavailable: 'Релето не отговори (CoolKit 504: офлайн или не изпълни заявката). Нищо не е записано.',
  noData: 'CoolKit потвърди заявката, но релето не изпрати данни до 10 секунди.',
  timeout: 'CoolKit не потвърди заявката до 4 секунди. Повторен опит не е правен.',
  busy: 'Връзката с eWeLink беше заета с друга заявка. Опитай пак след малко.',
  rejected: 'CoolKit отказа заявката.',
  invalidData: 'Релето върна данни, които не могат да се разчетат.',
}

const decodeErrors: Record<string, string> = {
  empty: 'празен низ', incompleteData: 'дължината не се дели на 6 (непълен низ)', tooLong: 'повече от 100 дни',
  invalidCharacters: 'знаци, които не са шестнадесетични', invalidDigits: 'десетична цифра над 9',
}

/** Refusals (the request was not sent): the server answers with an error status. */
const refusals: Record<string, string> = {
  rateLimited: 'Пробата за това реле вече е пускана през последните 10 минути. Опитай пак по-късно.',
  quotaExceeded: 'Бюджетът за заявки към eWeLink е изчерпан за днес.',
  socketUnavailable: 'Няма активна WebSocket връзка с eWeLink (изключена в конфигурацията или временно прекъсната).',
  deviceOffline: 'Релето е офлайн или няма пресни данни.',
  probeUnsupported: 'Това устройство не поддържа заявка за статистика.',
  forbidden: 'Само операторът на акаунта eWeLink може да пуска пробата.',
  notFound: 'Устройството не е назначено към този имот.',
}

export function probeRefusal(error: unknown) {
  const code = error instanceof ApiError ? error.code : undefined
  return code && Object.hasOwn(refusals, code) ? refusals[code]
    : error instanceof ApiError && error.status === 429 ? refusals.rateLimited
      : 'Заявката не беше изпратена. Опитай пак.'
}

/** The ⋯ menu item, the confirmation and the result dialog of the manual hundredDaysKwh probe (prompt 0093). */
export function useEnergyHistoryProbe(property: number, device: EwelinkDevice, timeZone: string) {
  const [asking, setAsking] = useState(false)
  const [result, setResult] = useState<EwelinkEnergyHistoryProbe | null>(null)
  const item: ActionMenuItem | null = device.canProbeEnergyHistory
    ? { label: `${probeLabel}…`, onSelect: () => setAsking(true) } : null
  const dialogs = device.canProbeEnergyHistory ? <>
    <ConfirmDialog open={asking} title={`${probeLabel}: ${device.name}`} confirmLabel="Изпрати заявката" cancelLabel="Отказ"
      onCancel={() => setAsking(false)}
      onConfirm={async () => {
        const answer = await api.probeEwelinkEnergyHistory(property, device.id)
        setAsking(false)
        setResult(answer)
      }}
      errorText={probeRefusal}>
      <p>Ще бъде изпратена една заявка за статистика към това реле. Затворените дни се записват само ако архивът на дневната енергия е включен.</p>
    </ConfirmDialog>
    <Modal open={!!result} wide title={`Дневни kWh за 100 дни · ${device.name}`} onClose={() => setResult(null)}>
      {result && <ProbeResult result={result} timeZone={timeZone} />}
    </Modal>
  </> : null
  return { item, dialogs }
}

export function ProbeResult({ result, timeZone }: { result: EwelinkEnergyHistoryProbe; timeZone: string }) {
  const [copied, setCopied] = useState<'yes' | 'failed' | null>(null)
  async function copy() {
    try {
      await navigator.clipboard.writeText(result.raw ?? '')
      setCopied('yes')
    } catch { setCopied('failed') }
  }
  const outcome = result.status === 'ok' ? null
    : `${outcomes[result.status] ?? `Неочакван резултат: ${result.status}.`}${result.providerCode != null && result.status === 'rejected' ? ` Код ${result.providerCode}.` : ''}`
  return <div className="probe-result">
    <p className="muted">Заявката е изпратена {formatDateTime(result.requestedAt, timeZone, { seconds: true })}. Нищо не е записано.</p>
    {outcome && <p role="alert" className="form-error">{outcome}
      {result.decodeError && ` (${decodeErrors[result.decodeError] ?? result.decodeError})`}</p>}
    {result.status === 'ok' && <dl className="probe-totals">
      <div><dt>7 дни</dt><dd>{kwh(result.last7Kwh ?? 0)}</dd></div>
      <div><dt>30 дни</dt><dd>{kwh(result.last30Kwh ?? 0)}</dd></div>
      <div><dt>100 дни</dt><dd>{kwh(result.last100Kwh ?? 0)}</dd></div>
      {result.closedKwh != null && <div><dt>Затворени дни</dt><dd>{kwh(result.closedKwh)}</dd></div>}
    </dl>}
    {result.status === 'ok' && <p className="muted">{result.archived
      ? 'Затворените дни са записани в архива като измерени.'
      : 'Нищо не е записано: архивът на дневната енергия е изключен.'}</p>}
    {result.raw != null && <>
      <p className="probe-raw-head">
        <span>Суров низ · {result.length} знака · {result.days.length} дни</span>
        <Button variant="outline" type="button" onClick={() => void copy()}><Copy size={15} aria-hidden /> Копирай суровия низ</Button>
        {copied && <span role="status" className="muted">{copied === 'yes' ? 'Копирано.' : 'Копирането не успя.'}</span>}
      </p>
      <code className="probe-raw">{result.raw}</code>
    </>}
    {result.days.length > 0 && <>
      <p className="muted">Група 0 е днешният ден (още незатворен) в часовата зона на имота; група i е днес − i дни.
        kWh = b0 + b1/10 + b2/100.{result.deviceTimeZone != null && ` Часова зона на устройството: ${result.deviceTimeZone > 0 ? '+' : ''}${result.deviceTimeZone}.`}</p>
      <div className="probe-table-wrap">
        <table className="probe-table">
          <caption className="sr-only">Дневна консумация по дни, най-новият ден първи</caption>
          <thead><tr><th scope="col">#</th><th scope="col">Дата</th><th scope="col">kWh</th><th scope="col">Сурова група</th></tr></thead>
          <tbody>{result.days.map(day => <tr key={day.index}>
            <td>{day.index}</td><td>{formatCalendarDate(day.date)}</td><td>{kwh(day.kwh)}</td><td><code>{day.group}</code></td>
          </tr>)}</tbody>
        </table>
      </div>
    </>}
  </div>
}
