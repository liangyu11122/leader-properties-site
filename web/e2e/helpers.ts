import { expect, test as base, type Page } from '@playwright/test'

const PIXEL = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/q842iQAAAABJRU5ErkJggg==', 'base64')

/** Isolation: tests never reach external hosts (OSM, fonts, tiles...). Anything off localhost is stubbed. */
export const test = base.extend({
  page: async ({ page }, run) => {
    await page.route((url) => !/^(localhost|127\.0\.0\.1)$/.test(url.hostname), (route) => {
      const type = route.request().resourceType()
      if (type === 'image') return route.fulfill({ status: 200, contentType: 'image/png', body: PIXEL })
      if (type === 'document') return route.fulfill({ status: 200, contentType: 'text/html', body: '<!doctype html><title>stub</title>' })
      return route.fulfill({ status: 200, contentType: 'text/plain', body: '' })
    })
    await run(page)
  },
})
export { expect }

export const API = 'http://localhost:5290'
export const ADMIN_USER = 'admin'
export const ADMIN_PASSWORD = 'zx7-kestrel-9271-quartz'

export const VIEWPORTS = [
  { name: '360x740', width: 360, height: 740 },
  { name: '390x844', width: 390, height: 844 },
  { name: '768x1024', width: 768, height: 1024 },
  { name: '1024x768', width: 1024, height: 768 },
  { name: '1440x900', width: 1440, height: 900 },
  { name: '844x390', width: 844, height: 390 },
]

export interface Ids { sale: number; rent: number; stress: number; suburb: string }

let cached: Ids | undefined
/** Looks up real listings in the test API so specs don't hard-code ids. */
export async function ids(): Promise<Ids> {
  if (cached) return cached
  const list = (await (await fetch(`${API}/api/properties?pageSize=100`)).json()) as { items: { id: number; listingType: string; suburbSlug: string }[] }
  const sale = list.items.find((p) => p.listingType === 'sale')!
  const rent = list.items.find((p) => p.listingType === 'rent')!
  let stress = sale.id
  for (const p of list.items) {
    const d = (await (await fetch(`${API}/api/properties/${p.id}`)).json()) as { images: string[] }
    if (d.images.length >= 50) { stress = p.id; break }
  }
  return (cached = { sale: sale.id, rent: rent.id, stress, suburb: sale.suburbSlug })
}

export async function signIn(page: Page) {
  // The CSRF token arrives with /api/auth/me; submitting before it lands is rejected.
  const me = page.waitForResponse((r) => r.url().includes('/api/auth/me') && r.ok())
  await page.goto('/staff-login')
  await me
  await page.getByLabel('Email or username').fill(ADMIN_USER)
  await page.getByLabel('Password').fill(ADMIN_PASSWORD)
  await page.getByRole('button', { name: 'Sign in' }).click()
  await expect(page.getByRole('link', { name: 'Admin' }).first()).toBeVisible()
  // Signing in lands on /admin, whose status panels start fetching right away. Let them finish: a test that navigates away
  // mid-flight makes WebKit log the cancelled fetches as page errors ("... due to access control checks") - a test race, not an app fault.
  // Bounded: it is a settling aid, not an assertion, and a slow runner must not burn the whole test timeout here.
  await page.waitForLoadState('networkidle', { timeout: 10_000 }).catch(() => {})
}

/** Scrolls top to bottom so lazy images load, then returns to the top. */
export async function scrollThrough(page: Page) {
  await page.evaluate(async () => {
    const h = document.documentElement.scrollHeight
    for (let y = 0; y < h; y += Math.max(300, innerHeight * 0.8)) { scrollTo(0, y); await new Promise((r) => setTimeout(r, 40)) }
    scrollTo(0, 0)
  })
}

export interface PageProblems { overflow: string | null; consoleErrors: string[]; failedRequests: string[]; brokenImages: string[] }

/** Collects console errors and failed requests from now on; call `.result()` after the page settled. */
export function watch(page: Page) {
  const consoleErrors: string[] = []
  const failedRequests: string[] = []
  // WebKit reports a fetch that was aborted by a navigation as an "access control checks" error (same-origin here, so it is not CORS).
  const webkitAbort = /due to access control checks/
  page.on('console', (m) => { if (m.type() === 'error' && !webkitAbort.test(m.text())) consoleErrors.push(m.text()) })
  page.on('pageerror', (e) => { if (!webkitAbort.test(e.message)) consoleErrors.push(`pageerror: ${e.message}`) })
  page.on('requestfailed', (r) => { if (!/net::ERR_ABORTED|NS_BINDING_ABORTED|cancelled/i.test(r.failure()?.errorText ?? '')) failedRequests.push(`${r.method()} ${r.url()} ${r.failure()?.errorText}`) })
  page.on('response', (r) => { if (r.status() >= 500 || (r.status() >= 400 && r.url().includes('/media/'))) failedRequests.push(`${r.status()} ${r.url()}`) })
  return {
    consoleErrors, failedRequests,
    async result(expectedConsole?: RegExp): Promise<PageProblems> {
      const overflow = await page.evaluate(() => {
        const de = document.documentElement
        if (de.scrollWidth <= innerWidth) return null
        const bad = Array.from(document.querySelectorAll('body *')).filter((e) => e.getBoundingClientRect().right > innerWidth + 1)
          .slice(0, 5).map((e) => `${e.tagName.toLowerCase()}${e.className && typeof e.className === 'string' ? '.' + e.className.split(' ')[0] : ''}`)
        return `scrollWidth ${de.scrollWidth} > viewport ${innerWidth}; wide: ${bad.join(', ')}`
      })
      const brokenImages = await page.evaluate(() =>
        Array.from(document.images).filter((i) => i.complete && i.naturalWidth === 0 && i.getBoundingClientRect().width > 0).map((i) => i.currentSrc || i.src))
      return {
        overflow, brokenImages, failedRequests,
        consoleErrors: expectedConsole ? consoleErrors.filter((c) => !expectedConsole.test(c)) : consoleErrors,
      }
    },
  }
}
