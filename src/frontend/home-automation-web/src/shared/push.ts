// Web Push for this browser: subscribe this device with the server's VAPID key, list and remove devices, send a test message.
export type PushKey = { available: boolean; publicKey: string | null; reason: string | null }
export type PushDevice = {
  id: number; label: string; service: string; createdAt: string; lastSuccessAt: string | null; lastFailureAt: string | null; failures: number
}
export type PushPreferences = {
  enabled: boolean; gridEpisodes: boolean; automationProblems: boolean; incidentMinSeverity: 'info' | 'warning' | 'critical'; reports: boolean
  surplusEpisodes: boolean; otherEpisodes: boolean; quietHours: boolean; quietFrom: string; quietTo: string
}
export const defaultPush: PushPreferences = {
  enabled: false, gridEpisodes: true, automationProblems: true, incidentMinSeverity: 'warning', reports: true, surplusEpisodes: false,
  otherEpisodes: false, quietHours: false, quietFrom: '22:00', quietTo: '07:00',
}

export class PushError extends Error {}

async function call<T>(path: string, options: RequestInit = {}): Promise<T> {
  const response = await fetch(`/api/v1${path}`, { ...options, headers: { Accept: 'application/json', ...options.headers }, credentials: 'same-origin' })
  if (!response.ok) {
    const problem: { title?: unknown } | null = await response.json().catch(() => null)
    throw new PushError(typeof problem?.title === 'string' && problem.title ? problem.title
      : response.status === 503 ? 'Push известията ще са налични след миграция 031 на базата.' : `Заявката не успя (${response.status}).`)
  }
  return response.status === 204 ? undefined as T : await response.json() as T
}

async function send<T>(path: string, method: 'POST' | 'DELETE', body?: object) {
  const token = await call<{ token: string }>('/session/csrf')
  return call<T>(path, { method, headers: { 'X-CSRF-TOKEN': token.token, ...(body && { 'Content-Type': 'application/json' }) }, body: body && JSON.stringify(body) })
}

export const pushApi = {
  key: (signal?: AbortSignal) => call<PushKey>('/push/key', { signal }),
  devices: (signal?: AbortSignal) => call<PushDevice[]>('/push/subscriptions', { signal }),
  subscribe: (subscription: { endpoint: string; keys: { p256dh: string; auth: string }; label: string }) =>
    send<{ id: number }>('/push/subscriptions', 'POST', subscription),
  remove: (id: number) => send<void>(`/push/subscriptions/${id}`, 'DELETE'),
  test: () => send<{ sent: number; removed: number; failed: number }>('/push/test', 'POST'),
}

/** Push needs a secure context (HTTPS or localhost), a service worker and the Push API. */
export function pushSupport(): 'supported' | 'insecure' | 'unsupported' {
  if (typeof window === 'undefined') return 'unsupported'
  if (!window.isSecureContext) return 'insecure'
  return 'serviceWorker' in navigator && 'PushManager' in window && 'Notification' in window ? 'supported' : 'unsupported'
}

function keyBytes(base64url: string) {
  const padded = base64url.replace(/-/g, '+').replace(/_/g, '/').padEnd(Math.ceil(base64url.length / 4) * 4, '=')
  return Uint8Array.from(atob(padded), character => character.charCodeAt(0))
}

/** “Chrome, Android” from the user agent, as the default device name. */
export function deviceLabel(agent = navigator.userAgent) {
  const browser = /Edg\//.test(agent) ? 'Edge' : /Firefox\//.test(agent) ? 'Firefox' : /Chrome\//.test(agent) ? 'Chrome' : /Safari\//.test(agent) ? 'Safari' : 'Браузър'
  const system = /Android/.test(agent) ? 'Android' : /iPhone|iPad/.test(agent) ? 'iOS' : /Windows/.test(agent) ? 'Windows' : /Mac OS/.test(agent) ? 'macOS'
    : /Linux/.test(agent) ? 'Linux' : ''
  return system ? `${browser}, ${system}` : browser
}

/** Asks for permission, registers the service worker and subscribes this browser; the server then sends to it. */
export async function subscribeThisDevice(publicKey: string, label = deviceLabel()) {
  const permission = await Notification.requestPermission()
  if (permission !== 'granted') throw new PushError('Браузърът не разреши известия за този сайт. Разреши ги от настройките на сайта.')
  const registration = await navigator.serviceWorker.register('/sw.js', { scope: '/' })
  await navigator.serviceWorker.ready
  const existing = await registration.pushManager.getSubscription()
  const subscription = existing ?? await registration.pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: keyBytes(publicKey) })
  const json = subscription.toJSON() as { endpoint?: string; keys?: { p256dh?: string; auth?: string } }
  if (!json.endpoint || !json.keys?.p256dh || !json.keys.auth) throw new PushError('Браузърът не върна абонамент.')
  return pushApi.subscribe({ endpoint: json.endpoint, keys: { p256dh: json.keys.p256dh, auth: json.keys.auth }, label })
}
