import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import type { ReactNode } from 'react'
import { afterEach, beforeEach, expect, it, vi } from 'vitest'
import { defaultPush, deviceLabel, pushApi } from '../../shared/push'
import { PushChoices, PushDevices } from './PushSettings'

function show(node: ReactNode) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(<QueryClientProvider client={client}>{node}</QueryClientProvider>)
}

const device = { id: 4, label: 'Chrome, Android', service: 'fcm.googleapis.com', createdAt: '2026-12-05T08:00:00Z', lastSuccessAt: '2026-12-05T08:05:00Z',
  lastFailureAt: null, failures: 0 }

let secure = true
beforeEach(() => {
  secure = true
  Object.defineProperty(window, 'isSecureContext', { configurable: true, get: () => secure })
  vi.spyOn(pushApi, 'key').mockResolvedValue({ available: true, publicKey: 'BKey', reason: null })
})
afterEach(() => {
  vi.restoreAllMocks()
  Reflect.deleteProperty(window, 'PushManager')
  Reflect.deleteProperty(navigator, 'serviceWorker')
})

function browserWithPush() {
  const subscribe = vi.fn().mockResolvedValue({
    toJSON: () => ({ endpoint: 'https://fcm.googleapis.com/fcm/send/phone', keys: { p256dh: 'BPhone', auth: 'secret' } }),
  })
  const registration = { pushManager: { getSubscription: vi.fn().mockResolvedValue(null), subscribe } }
  const register = vi.fn().mockResolvedValue(registration)
  Object.defineProperty(window, 'PushManager', { configurable: true, value: function PushManager() {} })
  Object.defineProperty(navigator, 'serviceWorker', { configurable: true, value: { register, ready: Promise.resolve(registration) } })
  vi.stubGlobal('Notification', Object.assign(function Notification() {}, { permission: 'default', requestPermission: vi.fn().mockResolvedValue('granted') }))
  return { register, subscribe }
}

it('subscribes this device with the server key, sends a test and removes a device', async () => {
  const { register, subscribe } = browserWithPush()
  const devices = vi.spyOn(pushApi, 'devices').mockResolvedValue([])
  const save = vi.spyOn(pushApi, 'subscribe').mockResolvedValue({ id: 4 })
  show(<PushDevices timeZone="Europe/Sofia" />)
  expect(await screen.findByText('Още няма абонирани устройства.')).toBeInTheDocument()
  devices.mockResolvedValue([device])
  await waitFor(() => expect(screen.getByRole('button', { name: 'Включи push на това устройство' })).toBeEnabled())
  fireEvent.click(screen.getByRole('button', { name: 'Включи push на това устройство' }))
  await waitFor(() => expect(save).toHaveBeenCalledWith({ endpoint: 'https://fcm.googleapis.com/fcm/send/phone', keys: { p256dh: 'BPhone', auth: 'secret' },
    label: expect.any(String) }))
  expect(register).toHaveBeenCalledWith('/sw.js', { scope: '/' })
  expect(subscribe).toHaveBeenCalledWith(expect.objectContaining({ userVisibleOnly: true }))
  expect(await screen.findByText('Push е включен на това устройство.')).toBeInTheDocument()
  const row = (await screen.findByText('Chrome, Android')).closest('tr')!
  expect(row).toHaveTextContent('fcm.googleapis.com')
  expect(row).toHaveTextContent('05.12.2026, 10:05')

  vi.spyOn(pushApi, 'test').mockResolvedValue({ sent: 1, removed: 0, failed: 0 })
  fireEvent.click(screen.getByRole('button', { name: 'Изпрати тестово известие' }))
  expect(await screen.findByText('Тестовото известие е изпратено до 1 устройство.')).toBeInTheDocument()
  const remove = vi.spyOn(pushApi, 'remove').mockResolvedValue(undefined)
  fireEvent.click(within(row).getByRole('button', { name: 'Премахни Chrome, Android' }))
  await waitFor(() => expect(remove).toHaveBeenCalledWith(4))
})

it('explains when push cannot work: plain HTTP, no support, no vault key, or a refused permission', async () => {
  vi.spyOn(pushApi, 'devices').mockResolvedValue([])
  secure = false
  const first = show(<PushDevices timeZone="Europe/Sofia" />)
  expect(await screen.findByText('Push работи само през HTTPS. Отвори приложението през HTTPS адреса му.')).toBeInTheDocument()
  expect(screen.getByRole('button', { name: 'Включи push на това устройство' })).toBeDisabled()
  first.unmount()

  secure = true
  const second = show(<PushDevices timeZone="Europe/Sofia" />)
  expect(await screen.findByText('Този браузър не поддържа push известия.')).toBeInTheDocument()
  second.unmount()

  browserWithPush()
  vi.spyOn(pushApi, 'key').mockResolvedValue({ available: false, publicKey: null, reason: 'Push needs the configuration vault key.' })
  const third = show(<PushDevices timeZone="Europe/Sofia" />)
  expect(await screen.findByText('Push needs the configuration vault key.')).toBeInTheDocument()
  third.unmount()

  vi.spyOn(pushApi, 'key').mockResolvedValue({ available: true, publicKey: 'BKey', reason: null })
  vi.stubGlobal('Notification', Object.assign(function Notification() {}, { permission: 'default', requestPermission: vi.fn().mockResolvedValue('denied') }))
  show(<PushDevices timeZone="Europe/Sofia" />)
  const button = await screen.findByRole('button', { name: 'Включи push на това устройство' })
  await waitFor(() => expect(button).toBeEnabled())
  fireEvent.click(button)
  expect(await screen.findByText(/Браузърът не разреши известия/)).toBeInTheDocument()
})

it('edits what goes out by push and names the device from the browser', () => {
  const change = vi.fn()
  show(<PushChoices value={{ ...defaultPush, enabled: true }} onChange={change} />)
  expect(screen.getByLabelText('Отпадане и връщане на мрежата (епизод)')).toBeChecked()
  expect(screen.getByLabelText('Начало и край на „Излишък от солар“')).not.toBeChecked()
  expect(screen.getByLabelText('Инциденти от аларми от')).toHaveValue('warning')
  fireEvent.click(screen.getByLabelText('Тихи часове (без Critical)'))
  expect(change).toHaveBeenLastCalledWith(expect.objectContaining({ quietHours: true, quietFrom: '22:00', quietTo: '07:00', reports: true }))
  expect(deviceLabel('Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Mobile Safari/537.36')).toBe('Chrome, Android')
})
