import type { Page, Request, Route } from '@playwright/test'

/** One request the page sent to the mocked API, as the test sees it. */
export type RecordedRequest = { method: string; path: string; search: URLSearchParams; body: unknown; headers: Record<string, string> }

type Reply = { status?: number; json?: unknown; delayMs?: number }
type Handler = (request: RecordedRequest) => Reply | unknown | Promise<Reply | unknown>
type Entry = { method: string; pattern: RegExp; handler: Handler }

const reply = (value: unknown): Reply =>
  value !== null && typeof value === 'object' && ('json' in value || 'status' in value) && Object.keys(value).every(key => ['status', 'json', 'delayMs'].includes(key))
    ? value as Reply : { json: value }

/**
 * A mocked /api/v1 for end-to-end tests. Handlers are matched newest first, so a test overrides a default by adding its own.
 * Anything without a handler answers 404 and is listed in `unhandled`, which the shared test fixture checks after each test.
 * The SignalR hub gets an answer that makes the client give up quietly, so pages fall back to their regular refresh.
 */
export class MockApi {
  private readonly entries: Entry[] = []
  readonly requests: RecordedRequest[] = []
  readonly unhandled: string[] = []

  on(method: string, path: string | RegExp, handler: Handler | object) {
    const pattern = typeof path === 'string' ? new RegExp(`^${path.replace(/[.*+?^${}()|[\]\\]/g, '\\$&').replace(/:\w+/g, '[^/]+')}$`) : path
    this.entries.unshift({ method, pattern, handler: typeof handler === 'function' ? handler as Handler : () => handler })
    return this
  }

  get(path: string | RegExp, handler: Handler | object) { return this.on('GET', path, handler) }
  post(path: string | RegExp, handler: Handler | object) { return this.on('POST', path, handler) }
  put(path: string | RegExp, handler: Handler | object) { return this.on('PUT', path, handler) }
  delete(path: string | RegExp, handler: Handler | object) { return this.on('DELETE', path, handler) }

  /** Requests other than reads and the antiforgery token: what the page asked the server to change. */
  writes(path?: string | RegExp) {
    return this.requests.filter(item => item.method !== 'GET' && item.path !== '/session/csrf' &&
      (path === undefined || (typeof path === 'string' ? item.path === path : path.test(item.path))))
  }

  async install(page: Page) {
    await page.route('**/hubs/**', route => route.fulfill({ status: 200, contentType: 'application/json', body: '{}' }))
    await page.route('**/api/v1/**', route => this.handle(route))
  }

  private async handle(route: Route) {
    const request: Request = route.request()
    const url = new URL(request.url())
    const path = url.pathname.replace(/^\/api\/v1/, '')
    let body: unknown = null
    const text = request.postData()
    if (text) {
      try { body = JSON.parse(text) } catch { body = text }
    }
    const recorded: RecordedRequest = { method: request.method(), path, search: url.searchParams, body, headers: request.headers() }
    this.requests.push(recorded)
    const entry = this.entries.find(item => item.method === recorded.method && item.pattern.test(path))
    if (!entry) {
      this.unhandled.push(`${recorded.method} ${path}${url.search}`)
      await route.fulfill({ status: 404, contentType: 'application/json', body: '{"title":"Not mocked"}' })
      return
    }
    const answer = reply(await entry.handler(recorded))
    if (answer.delayMs) await new Promise(resolve => setTimeout(resolve, answer.delayMs))
    const status = answer.status ?? (answer.json === undefined ? 204 : 200)
    await route.fulfill(status === 204
      ? { status }
      : { status, contentType: 'application/json', body: JSON.stringify(answer.json ?? null) })
  }
}
