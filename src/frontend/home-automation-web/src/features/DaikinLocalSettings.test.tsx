import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, expect, it, vi } from 'vitest'
import { api, ApiError } from '../shared/api'
import type { DaikinLocalSettings as Settings } from '../shared/types'
import { DaikinLocalSettings, isPrivateAddress } from './DaikinLocalSettings'

const property = { id: 3, name: 'Fixture property', timeZone: 'Europe/Sofia' }
const settings: Settings = {
  canEdit: true, revision: 2, enabled: true, pollSeconds: 60,
  devices: [{ host: '192.168.0.110', deviceId: 7, state: 'Reachable', lastSuccessAt: new Date(Date.now() - 120_000).toISOString() }],
  candidates: [{ deviceId: 7, name: 'Sturgel Kitchen' }, { deviceId: 8, name: 'Sturgel Room 1' }],
  source: 'profile', disabledByInstallation: false, minimumPollSeconds: 15, maximumPollSeconds: 900,
}

function show() {
  render(<QueryClientProvider client={new QueryClient()}><DaikinLocalSettings property={property} /></QueryClientProvider>)
}

afterEach(() => vi.restoreAllMocks())

it('accepts only private IPv4 literals', () => {
  for (const host of ['10.0.0.5', '172.16.1.1', '172.31.255.255', '192.168.0.110']) expect(isPrivateAddress(host)).toBe(true)
  for (const host of ['8.8.8.8', '172.32.0.1', '192.169.0.1', '127.0.0.1', '192.168.0.1:80', 'kitchen.local', '192.168.000.1', '', '192.168.0'])
    expect(isPrivateAddress(host)).toBe(false)
})

it('shows the units with their state and saves an added unit with the revision', async () => {
  vi.spyOn(api, 'daikinLocal').mockResolvedValue(settings)
  const save = vi.spyOn(api, 'saveDaikinLocal').mockResolvedValue(undefined)
  show()
  const form = within(await screen.findByRole('form', { name: 'Daikin локално' }))
  expect(form.getByRole('switch')).toBeChecked()
  expect(form.getByText('Достъпен · преди 2 мин')).toBeInTheDocument()
  fireEvent.click(form.getByRole('button', { name: 'Добави уред' }))
  const units = form.getAllByRole('listitem')
  expect(units).toHaveLength(2)
  expect(within(units[1]).getByLabelText('Уред')).toHaveValue('8')
  // Every candidate is used now.
  expect(form.getByRole('button', { name: 'Добави уред' })).toBeDisabled()
  fireEvent.change(within(units[1]).getByLabelText('IP адрес'), { target: { value: '8.8.8.8' } })
  fireEvent.click(form.getByRole('button', { name: 'Запази' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('частен IPv4 адрес')
  expect(save).not.toHaveBeenCalled()
  fireEvent.change(within(units[1]).getByLabelText('IP адрес'), { target: { value: ' 192.168.0.121 ' } })
  fireEvent.change(form.getByLabelText('Интервал (секунди)'), { target: { value: '30' } })
  fireEvent.click(form.getByRole('button', { name: 'Запази' }))
  await screen.findByText('Запазено. Важи веднага, без рестарт.')
  expect(save).toHaveBeenCalledWith(3, { revision: 2, enabled: true, pollSeconds: 30,
    devices: [{ host: '192.168.0.110', deviceId: 7 }, { host: '192.168.0.121', deviceId: 8 }] })
})

it('removes a unit and can switch the source off without units', async () => {
  vi.spyOn(api, 'daikinLocal').mockResolvedValue(settings)
  const save = vi.spyOn(api, 'saveDaikinLocal').mockResolvedValue(undefined)
  show()
  const form = within(await screen.findByRole('form', { name: 'Daikin локално' }))
  fireEvent.click(form.getByRole('button', { name: 'Премахни Sturgel Kitchen' }))
  fireEvent.click(form.getByRole('button', { name: 'Запази' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('поне един уред')
  fireEvent.click(form.getByRole('switch'))
  fireEvent.click(form.getByRole('button', { name: 'Запази' }))
  await waitFor(() => expect(save).toHaveBeenCalledWith(3, { revision: 2, enabled: false, pollSeconds: 60, devices: [] }))
})

it('is read-only for other roles and explains the installation switch and an unimported configuration', async () => {
  vi.spyOn(api, 'daikinLocal').mockResolvedValue({ ...settings, canEdit: false, source: 'configuration', disabledByInstallation: true })
  show()
  const form = within(await screen.findByRole('form', { name: 'Daikin локално' }))
  expect(form.getByRole('switch')).toBeDisabled()
  expect(form.queryByRole('button', { name: 'Запази' })).not.toBeInTheDocument()
  expect(screen.getByText(/DaikinLocal:Enabled=false/)).toBeInTheDocument()
  expect(screen.getByText(/още не са импортирани/)).toBeInTheDocument()
  expect(screen.getByText(/Само Owner и Admin/)).toBeInTheDocument()
})

it('reports a conflict and a server validation problem, and stays hidden before the vault schema', async () => {
  const read = vi.spyOn(api, 'daikinLocal').mockResolvedValue(settings)
  const save = vi.spyOn(api, 'saveDaikinLocal').mockRejectedValueOnce(new ApiError(409))
    .mockRejectedValueOnce(new ApiError(400, undefined, 'Every unit must be a current Daikin air conditioner of this property.'))
  show()
  const form = within(await screen.findByRole('form', { name: 'Daikin локално' }))
  fireEvent.click(form.getByRole('button', { name: 'Запази' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('променени междувременно')
  expect(read).toHaveBeenCalledTimes(2)
  fireEvent.click(within(await screen.findByRole('form', { name: 'Daikin локално' })).getByRole('button', { name: 'Запази' }))
  expect(await screen.findByRole('alert')).toHaveTextContent('Настройките не са валидни: Every unit must be')
  expect(save).toHaveBeenCalledTimes(2)
})

it('renders nothing when the route is unavailable', async () => {
  const read = vi.spyOn(api, 'daikinLocal').mockRejectedValue(new ApiError(503))
  const { container } = render(<QueryClientProvider client={new QueryClient()}><DaikinLocalSettings property={property} /></QueryClientProvider>)
  await waitFor(() => expect(read).toHaveBeenCalled())
  await waitFor(() => expect(container).toBeEmptyDOMElement())
})
