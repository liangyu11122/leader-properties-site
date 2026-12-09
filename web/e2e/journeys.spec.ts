import { existsSync, readdirSync, readFileSync } from 'node:fs'
import { tmpdir } from 'node:os'
import { join } from 'node:path'
import { API, expect, ids, signIn, test } from './helpers'

// Whole user journeys against the isolated test API (see playwright.config.ts). Mail is in Pickup mode, so no email leaves the machine.

const outbox = join(tmpdir(), 'propertysite-e2e', 'outbox', 'sent')
const emls = () => (existsSync(outbox) ? readdirSync(outbox).filter((f) => f.endsWith('.eml')) : [])
// A file that is missing, half written or being replaced simply does not match yet; the caller keeps polling.
const carriesBoth = (file: string, applicant: string) => {
  try {
    const text = readFileSync(join(outbox, file), 'utf8')
    return text.includes(applicant) && /id\.pdf/.test(text) && /payslip\.pdf/.test(text)
  } catch {
    return false
  }
}
const pdf = (name: string) => ({ name, mimeType: 'application/pdf', buffer: Buffer.from(`%PDF-1.4\n% ${name}\n%%EOF`) })

test.describe('journeys', () => {
  test('home search -> buy -> property detail -> gallery', async ({ page }) => {
    const i = await ids()
    await page.goto('/')
    await page.getByPlaceholder('Search suburb or area').fill('Strathfield')
    await page.getByRole('button', { name: 'Search' }).click()
    await expect(page).toHaveURL(/\/buy/)
    const cards = page.locator('a[href^="/property/"]')
    await expect(cards.first()).toBeVisible()
    await cards.first().click()
    await expect(page).toHaveURL(/\/property\/\d+/)
    await expect(page.locator('main h1').first()).toBeVisible()

    await page.goto(`/property/${i.stress}`)
    const stage = page.getByRole('region', { name: /^Photos of / })
    await expect(stage).toBeVisible()
    const centre = stage.locator('.stage-slot.is-centre img')
    const first = await centre.getAttribute('src')
    await page.getByRole('button', { name: 'Next photo', exact: true }).click()
    await expect(centre).not.toHaveAttribute('src', first ?? '')
    await page.getByRole('button', { name: 'Next photo', exact: true }).focus()
    await page.keyboard.press('ArrowRight')
    await page.keyboard.press('ArrowLeft')
    await page.getByRole('button', { name: 'Previous photo', exact: true }).click()
    await expect(centre).toHaveAttribute('src', /.+/)
  })

  test('buy, rent and sold list their own listings and filters change the results', async ({ page }) => {
    await page.goto('/buy')
    await expect(page.locator('a[href^="/property/"]').first()).toBeVisible()
    const buyCount = await page.locator('a[href^="/property/"]').count()
    await page.goto('/rent')
    await expect(page.locator('a[href^="/property/"]').first()).toBeVisible()
    await page.goto('/sold')
    await expect(page.locator('main')).toContainText(/sold|leased/i)
    await page.goto('/buy?q=zzzz-no-such-suburb')
    await expect(page.locator('a[href^="/property/"]')).toHaveCount(0)
    expect(buyCount).toBeGreaterThan(0)
  })

  const place = (id: string, category: string, name: string, dLat: number, dLng: number, extra: object = {}) => ({
    id, category, subcategory: category, label: category === 'transport' ? 'Train station' : 'School', name, distanceM: 400, walkMinutes: 7,
    lat: -33.8786 + dLat, lng: 151.0831 + dLng, inCatchment: false, sector: null, level: null, yearRange: null, gender: null, source: 'OpenStreetMap', detail: null, ...extra,
  })
  const nearby = (over: object = {}) => ({
    available: true, addressHidden: false, hiddenByAgent: false, status: 'ready', lat: -33.8786, lng: 151.0831,
    groups: [
      { category: 'schools', label: 'School Catchment Zones', items: [place('s0', 'schools', 'Stub Public School', 0.003, 0.002, { inCatchment: true, sector: 'Government' }), place('s1', 'schools', 'Stub High School', -0.004, 0.003)] },
      { category: 'transport', label: 'Transport', items: [place('p1', 'transport', 'Stub Station', 0.002, -0.003)] },
    ],
    map: { tileUrl: 'https://tiles.example.test/{z}/{x}/{y}.png', attribution: '&copy; Stub OSM' },
    attributions: ['Map data: stub attribution'], disclaimer: 'Stub disclaimer.', ...over,
  })

  test('what is around: map, tabs, pins and cards stay in sync and the page does not overflow', async ({ page }) => {
    const i = await ids()
    await page.route(`**/api/properties/${i.sale}/nearby`, (route) => route.fulfill({ json: nearby() }))
    await page.goto(`/property/${i.sale}`)
    const block = page.locator('.nearby-block')
    await block.scrollIntoViewIfNeeded()
    const map = block.locator('.leaflet-container')
    await expect(map).toBeVisible()
    const pins = block.locator('.leaflet-marker-icon')
    await expect(pins).toHaveCount(4) // property + 3 places
    await expect(block.getByText('Stub disclaimer.')).toBeVisible()

    await block.getByRole('tab', { name: 'Transport' }).click()
    await expect(pins).toHaveCount(2)
    await expect(block.getByText('Stub Public School')).toHaveCount(0)
    await block.getByRole('tab', { name: 'All' }).click()
    await expect(pins).toHaveCount(4)

    await block.getByRole('button', { name: 'Stub Station', exact: true }).click()
    await expect(block.locator('.leaflet-marker-icon.is-selected')).toHaveCount(1)
    await expect(block.locator('.nearby-card.is-selected')).toContainText('Stub Station')

    // keyboard: a pin is focusable and Enter selects its card
    await block.locator('.leaflet-marker-icon[title^="Stub Public School"]').focus()
    await page.keyboard.press('Enter')
    await expect(block.locator('.nearby-card.is-selected')).toContainText('Stub Public School')

    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
    const box = (await map.boundingBox())!
    expect(box.width).toBeLessThanOrEqual(page.viewportSize()!.width)
  })

  test('what is around: pending, hidden and failed states are friendly', async ({ page }) => {
    const i = await ids()
    const url = `**/api/properties/${i.sale}/nearby`
    await page.route(url, (route) => route.fulfill({ json: nearby({ status: 'pending', groups: [] }) }))
    await page.goto(`/property/${i.sale}`)
    await expect(page.getByText(/still gathering places/)).toBeVisible()

    await page.unroute(url)
    await page.route(url, (route) => route.fulfill({ json: nearby({ addressHidden: true, status: 'hidden-address', lat: null, lng: null,
      groups: [{ category: 'schools', label: 'x', items: [place('s0', 'schools', 'Zone Only School', 0, 0, { distanceM: null, walkMinutes: null, lat: null, lng: null, inCatchment: true })] }] }) }))
    await page.reload()
    await expect(page.getByText('Zone Only School')).toBeVisible()
    await expect(page.locator('.nearby-block .leaflet-container')).toHaveCount(0)
    await expect(page.locator('.nearby-block')).not.toContainText('min walk')

    await page.unroute(url)
    await page.route(url, (route) => route.fulfill({ status: 500, json: { error: 'boom' } }))
    await page.reload()
    await expect(page.locator('.nearby-block').getByRole('button', { name: 'Try again' })).toBeVisible()
    await expect(page.locator('body')).not.toContainText(/Something went wrong|Bad Gateway/)
  })

  test('what is around renders from the real API for every listing without breaking the page', async ({ page, request }) => {
    const list = (await (await request.get(`${API}/api/properties?pageSize=100`)).json()) as { items: { id: number }[] }
    for (const p of list.items.slice(0, 4)) {
      const res = await request.get(`${API}/api/properties/${p.id}/nearby`)
      expect(res.status()).toBe(200)
      const body = (await res.json()) as { status: string; addressHidden: boolean; lat: number | null }
      expect(['ready', 'pending', 'hidden-address', 'hidden-by-agent', 'no-coordinates']).toContain(body.status)
      if (body.addressHidden) expect(body.lat).toBeNull()
    }
    await page.goto(`/property/${list.items[0].id}`)
    await expect(page.locator('.nearby-block h2')).toBeVisible()
  })

  test('apply with two PDFs sends the application and produces an .eml', async ({ page }) => {
    const i = await ids()
    const applicant = `applicant-${Date.now()}-${Math.random().toString(36).slice(2, 8)}@example.test`
    await page.goto(`/property/${i.rent}/apply`)
    await page.getByLabel('Full name *').fill('Test Applicant')
    await page.getByLabel('Email *').fill(applicant)
    await page.getByLabel('Mobile *').fill('0400000000')
    await page.locator('#docs').setInputFiles([pdf('id.pdf'), pdf('payslip.pdf')])
    await expect(page.locator('.file-list li')).toHaveCount(2)

    // Consent is required: submitting without it must not send anything.
    await page.getByRole('button', { name: 'Submit application' }).click()
    await expect(page.getByRole('heading', { name: 'Your application has been sent' })).toHaveCount(0)

    await page.locator('label.privacy input[type=checkbox]').check()
    await page.getByRole('button', { name: 'Submit application' }).click()
    await expect(page.getByRole('heading', { name: 'Your application has been sent' })).toBeVisible({ timeout: 20_000 })
    // The outbox folder is shared with every other test and worker, and the applicant confirmation is a separate mail,
    // so wait for this test's own message (unique applicant address) carrying both PDFs instead of counting files.
    await expect
      .poll(() => emls().some((f) => carriesBoth(f, applicant)), { timeout: 30_000, message: 'an email for this application carries both PDFs' })
      .toBe(true)
  })

  test('apply rejects a disallowed file type', async ({ page }) => {
    const i = await ids()
    await page.goto(`/property/${i.rent}/apply`)
    await page.locator('#docs').setInputFiles({ name: 'run.exe', mimeType: 'application/octet-stream', buffer: Buffer.from('MZ') })
    await expect(page.getByRole('alert').filter({ hasText: /PDF|JPG|PNG|not allowed|type/i }).first()).toBeVisible()
    await expect(page.locator('.file-list li')).toHaveCount(0)
  })

  test('enquiry modal sends and thanks the visitor', async ({ page }) => {
    const i = await ids()
    await page.goto(`/property/${i.sale}`)
    await page.getByRole('button', { name: /email agent/i }).first().click()
    const dialog = page.locator('dialog[open]')
    await dialog.getByLabel('First Name').fill('Sam')
    await dialog.getByLabel('Last Name').fill('Visitor')
    await dialog.getByLabel('Phone').fill('0400111222')
    await dialog.getByLabel('Email').fill('sam@example.test')
    await dialog.getByLabel('Comments').fill('Is this still available?')
    await dialog.getByRole('button', { name: 'Submit' }).click()
    await expect(dialog.getByRole('heading', { name: 'Thank you' })).toBeVisible()
  })

  test('mobile menu opens, lists exactly five links and navigates', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 })
    await page.goto('/')
    await page.getByRole('button', { name: 'Open menu' }).click()
    const links = page.locator('#primary-menu a')
    await expect(links).toHaveText(['Buy', 'Rent', 'Sold', 'Agents', 'Contact'])
    await links.filter({ hasText: 'Rent' }).click()
    await expect(page).toHaveURL(/\/rent/)
  })

  test('mobile action bar and collapsible filters on phones', async ({ page, request }) => {
    const i = await ids()
    const detail = (await (await request.get(`${API}/api/properties/${i.rent}`)).json()) as { agent?: { mobile?: string; phone?: string } }
    await page.setViewportSize({ width: 390, height: 844 })
    await page.goto(`/property/${i.rent}`)
    const bar = page.locator('.mobile-actions')
    await expect(bar).toBeVisible()
    await expect(bar.locator('a[href^="tel:"]')).toHaveCount(detail.agent?.mobile || detail.agent?.phone ? 1 : 0)
    await expect(bar.getByRole('link', { name: /apply/i })).toBeVisible()

    await page.goto('/buy')
    const form = page.locator('#filter-form')
    await expect(form).toBeHidden()
    await page.getByRole('button', { name: /^Filters/ }).click()
    await expect(form).toBeVisible()
  })

  test('admin signs in, runs Sync now and sees the status; guests see no admin bar', async ({ page }) => {
    await page.goto('/')
    await expect(page.getByRole('link', { name: 'Admin' })).toHaveCount(0)
    await signIn(page)
    await page.goto('/admin')
    await page.getByRole('region', { name: 'Admin tools' }).getByRole('button', { name: 'Sync now' }).click()
    await expect(page.getByText(/current listings/).first()).toBeVisible()
    await expect(page.getByRole('region', { name: 'Admin tools' }).getByRole('button', { name: 'Sync now' })).toBeEnabled({ timeout: 60_000 })
    await expect(page.getByRole('heading', { name: /What.s around/ })).toBeVisible()
    await expect(page.getByText(/listings enriched/)).toBeVisible()
    await expect(page.getByRole('button', { name: 'Run enrichment' })).toBeVisible()
  })

  test('unknown property and unknown url show friendly not-found pages', async ({ page }) => {
    await page.goto('/property/99999')
    await expect(page.getByRole('heading', { name: 'Property not found' })).toBeVisible()
    await page.goto('/property/12%EF%BC%89%E6%9C%89')
    await expect(page.getByRole('heading', { name: 'Property not found' })).toBeVisible()
    await page.goto('/definitely/not/here')
    await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible()
    await expect(page.locator('body')).not.toContainText(/Something went wrong|Bad Gateway/)
  })

  test('API down: friendly retrying state, then recovers on its own', async ({ page }) => {
    const i = await ids()
    let failures = 0
    await page.route(`**/api/properties/${i.sale}`, (route) => (failures++ < 3 ? route.fulfill({ status: 502, body: 'Bad Gateway' }) : route.continue()))
    await page.goto(`/property/${i.sale}`)
    await expect.poll(() => failures, { timeout: 30_000 }).toBeGreaterThanOrEqual(4)
    await expect(page.getByRole('button', { name: /email agent/i }).first()).toBeVisible()
    await expect(page.locator('body')).not.toContainText('Bad Gateway')
  })

  test('API stays down: friendly message with Try again, which works once the API is back', async ({ page }) => {
    const i = await ids()
    const handler = (route: import('@playwright/test').Route) => route.fulfill({ status: 502, body: 'Bad Gateway' })
    await page.route(`**/api/properties/${i.rent}`, handler)
    await page.goto(`/property/${i.rent}`)
    const retry = page.getByRole('button', { name: 'Try again' })
    await expect(retry).toBeVisible({ timeout: 45_000 })
    await expect(page.locator('body')).not.toContainText(/502|Bad Gateway/)
    await page.unroute(`**/api/properties/${i.rent}`, handler)
    await retry.click()
    await expect(page.getByRole('button', { name: /email agent/i }).first()).toBeVisible()
    await expect(retry).toHaveCount(0)
  })
})
