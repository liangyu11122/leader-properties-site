import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { api, ApiError } from './api'

const json = (status: number, body?: unknown) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

let fetchMock: ReturnType<typeof vi.fn>

beforeEach(() => {
  vi.useFakeTimers()
  fetchMock = vi.fn()
  vi.stubGlobal('fetch', fetchMock)
})
afterEach(() => vi.useRealTimers())

// Runs the promise while advancing fake time so the retry back-off elapses instantly.
async function settle<T>(p: Promise<T>) {
  const r = p.then((v) => ({ ok: true as const, v }), (e: unknown) => ({ ok: false as const, e }))
  await vi.advanceTimersByTimeAsync(60_000)
  return r
}

describe('api request()', () => {
  it('retries a GET on 502/503/504 and then succeeds', async () => {
    fetchMock.mockResolvedValueOnce(json(502)).mockResolvedValueOnce(json(503)).mockResolvedValueOnce(json(504))
      .mockResolvedValueOnce(json(200, { id: 7 }))
    const r = await settle(api.property(7))
    expect(r).toEqual({ ok: true, v: { id: 7 } })
    expect(fetchMock).toHaveBeenCalledTimes(4)
  })

  it('retries after network errors (API restarting)', async () => {
    fetchMock.mockRejectedValueOnce(new TypeError('Failed to fetch')).mockResolvedValueOnce(json(200, []))
    const r = await settle(api.suburbs())
    expect(r.ok).toBe(true)
    expect(fetchMock).toHaveBeenCalledTimes(2)
  })

  it('gives up after about 15 seconds with a friendly message, never the raw status text', async () => {
    fetchMock.mockImplementation(() => Promise.resolve(new Response('<html>Bad Gateway</html>', { status: 502, statusText: 'Bad Gateway' })))
    const r = await settle(api.suburbs())
    expect(r.ok).toBe(false)
    const e = (r as { e: ApiError }).e
    expect(e).toBeInstanceOf(ApiError)
    expect(e.message).not.toMatch(/502|Bad Gateway/)
    expect(e.message).toMatch(/couldn.t load this right now/i)
    expect(fetchMock.mock.calls.length).toBeGreaterThan(3)
    expect(fetchMock.mock.calls.length).toBeLessThan(25)
  })

  it('reports an unreachable server in plain words after repeated network failures', async () => {
    fetchMock.mockRejectedValue(new TypeError('Failed to fetch'))
    const r = await settle(api.suburbs())
    expect((r as { e: ApiError }).e.message).toMatch(/couldn.t reach the server/i)
  })

  it('does not retry a POST', async () => {
    fetchMock.mockResolvedValue(json(502))
    const r = await settle(api.enquire({ name: 'A' }))
    expect(r.ok).toBe(false)
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('does not retry client errors and exposes the status and field errors', async () => {
    fetchMock.mockResolvedValue(json(400, { error: 'Please fix the highlighted fields.', errors: { email: 'Required' } }))
    const r = await settle(api.enquire({ name: 'A' }))
    const e = (r as { e: ApiError }).e
    expect(e.status).toBe(400)
    expect(e.fields).toEqual({ email: 'Required' })
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('maps 404 to a friendly message without retrying', async () => {
    fetchMock.mockResolvedValue(new Response(null, { status: 404, statusText: 'Not Found' }))
    const r = await settle(api.suburb('nowhere'))
    const e = (r as { e: ApiError }).e
    expect(e.status).toBe(404)
    expect(e.message).not.toMatch(/Not Found/)
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('treats a non-numeric property id as not found without calling the API', async () => {
    const r = await settle(api.property('12\uFF09\u6709'))
    expect((r as { e: ApiError }).e.status).toBe(404)
    expect(fetchMock).not.toHaveBeenCalled()
  })
})

const authInfo = (csrfToken: string) => ({ isAuthenticated: false, role: 'guest', username: null, csrfToken })
const csrf400 = () => json(400, { error: 'Invalid or missing CSRF token. Reload the page and try again.' })

describe('auth CSRF handling', () => {
  it('two concurrent me() calls share one request, and a later call fetches again', async () => {
    fetchMock.mockImplementation(() => Promise.resolve(json(200, authInfo('t1'))))
    const [a, b] = await Promise.all([api.me(), api.me()])
    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(a).toBe(b)
    await api.me()
    expect(fetchMock).toHaveBeenCalledTimes(2)
  })

  it('login refreshes the token and retries exactly once after a CSRF 400', async () => {
    fetchMock
      .mockResolvedValueOnce(csrf400())
      .mockResolvedValueOnce(json(200, authInfo('fresh')))
      .mockResolvedValueOnce(json(200, { ...authInfo('after'), isAuthenticated: true, role: 'admin', username: 'admin' }))
    const r = await api.login('admin', 'pw')
    expect(r.isAuthenticated).toBe(true)
    expect(fetchMock.mock.calls.map((c) => c[0])).toEqual(['/api/auth/login', '/api/auth/me', '/api/auth/login'])
    const retry = fetchMock.mock.calls[2][1] as RequestInit
    expect((retry.headers as Record<string, string>)['X-CSRF-TOKEN']).toBe('fresh')
  })

  it('login gives up after one retry if the CSRF 400 repeats', async () => {
    fetchMock
      .mockResolvedValueOnce(csrf400())
      .mockResolvedValueOnce(json(200, authInfo('fresh')))
      .mockResolvedValueOnce(csrf400())
    await expect(api.login('admin', 'pw')).rejects.toMatchObject({ status: 400 })
    expect(fetchMock).toHaveBeenCalledTimes(3)
  })

  it.each([401, 429])('login does not retry after %i', async (status) => {
    fetchMock.mockResolvedValue(json(status, { error: 'Nope' }))
    await expect(api.login('admin', 'pw')).rejects.toMatchObject({ status })
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it('login does not retry a validation 400 that is not about CSRF', async () => {
    fetchMock.mockResolvedValue(json(400, { error: 'Username and password are required.' }))
    await expect(api.login('', '')).rejects.toMatchObject({ status: 400 })
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })
})
