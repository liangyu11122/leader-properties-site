import { expect, ids, test, watch } from './helpers'
import type { Page } from '@playwright/test'

const WIDTHS = [390, 768, 1280, 1920] as const
const isBlue = ([r, g, b]: number[]) => b - r >= 20 && b >= g

async function rgb(page: Page, selector: string, prop: 'backgroundColor' | 'color' | 'borderTopColor') {
  const v = await page.locator(selector).first().evaluate((e, p) => getComputedStyle(e)[p as 'color'], prop)
  return (v.match(/[\d.]+/g) ?? []).slice(0, 3).map(Number)
}

const imgLoaded = (page: Page, selector: string) =>
  page.locator(selector).first().evaluate((e) => (e as HTMLImageElement).complete && (e as HTMLImageElement).naturalWidth > 0)

test.describe('home search tabs', () => {
  test('Buy / Rent / Sold / Agents navigate straight away and carry the typed suburb', async ({ page }) => {
    await page.goto('/')
    const tabs = page.getByRole('navigation', { name: 'Property search category' })
    await page.getByPlaceholder('Search suburb or area').fill('Burwood')
    await tabs.getByRole('link', { name: 'Rent' }).click()
    await expect(page).toHaveURL(/\/rent\?q=Burwood$/)
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible()

    await page.goto('/')
    await page.getByPlaceholder('Search suburb or area').fill('Strathfield')
    await tabs.getByRole('link', { name: 'Sold' }).click()
    await expect(page).toHaveURL(/\/sold\?q=Strathfield$/)

    await page.goto('/')
    await page.getByPlaceholder('Search suburb or area').fill('Strathfield')
    await tabs.getByRole('link', { name: 'Buy' }).click()
    await expect(page).toHaveURL(/\/buy\?q=Strathfield$/)

    await page.goto('/')
    await page.getByPlaceholder('Search suburb or area').fill('Strathfield')
    await tabs.getByRole('link', { name: 'Agents' }).click()
    await expect(page).toHaveURL(/\/agents$/)

    await page.goto('/')
    await tabs.getByRole('link', { name: 'Rent' }).click()
    await expect(page).toHaveURL(/\/rent$/)
  })

  test('Search still goes to /buy and Filters to /buy', async ({ page }) => {
    await page.goto('/')
    await page.getByPlaceholder('Search suburb or area').fill('Burwood')
    await page.getByRole('button', { name: 'Search' }).click()
    await expect(page).toHaveURL(/\/buy\?q=Burwood$/)
    await page.goto('/')
    await page.getByRole('button', { name: 'Filters' }).click()
    await expect(page).toHaveURL(/\/buy$/)
  })
})

test.describe('slideshows', () => {
  test('a public inner page animates the three stock photos', async ({ page }) => {
    await page.clock.install()
    await page.goto('/contact')
    await expect.poll(() => imgLoaded(page, '.page-hero .ss-slide.is-active img')).toBe(true)
    await expect.poll(() => page.locator('.page-hero .ss-slide img').count()).toBe(2)
    await expect.poll(() => page.locator('.page-hero .ss-slide img').nth(1).evaluate((e) => (e as HTMLImageElement).complete)).toBe(true)
    const first = await page.locator('.page-hero .ss-slide.is-active img').getAttribute('src')
    await page.clock.runFor(8600)
    await expect.poll(() => page.locator('.page-hero .ss-slide.is-active img').getAttribute('src')).not.toBe(first)
  })

  test('inner pages differ in their first photo and staff login stays static', async ({ page }) => {
    await page.goto('/contact')
    const a = await page.locator('.page-hero .ss-slide.is-active img').getAttribute('src')
    await page.goto('/agents')
    const b = await page.locator('.page-hero .ss-slide.is-active img').getAttribute('src')
    expect(a).not.toBe(b)
    await page.goto('/staff-login')
    await expect(page.locator('.page-hero .ss')).toHaveClass(/ss-single/)
  })

  test('under reduced motion the home hero shows a photo (the property carousel is covered in stage.spec.ts)', async ({ page }) => {
    await page.emulateMedia({ reducedMotion: 'reduce' })
    await page.goto('/')
    const opacity = await page.locator('.hero-bg-one').evaluate((e) => getComputedStyle(e).opacity)
    expect(Number(opacity)).toBeGreaterThan(0.9)
    expect(await page.locator('.hero-bg-two').evaluate((e) => getComputedStyle(e).opacity)).toBe('0')
  })
})

test.describe('no horizontal overflow on the restyled pages', () => {
  for (const w of WIDTHS) {
    test(`at ${w}px`, async ({ page }) => {
      const i = await ids()
      await page.setViewportSize({ width: w, height: 900 })
      for (const path of ['/', `/property/${i.sale}`, '/buy', '/sold', '/agents', '/contact', '/suburbs', '/staff-login']) {
        const w$ = watch(page)
        await page.goto(path)
        await page.waitForLoadState('networkidle')
        const r = await w$.result()
        expect(r.overflow, `${path} overflow`).toBeNull()
      }
    })
  }
})

test.describe('Menu pill', () => {
  test('is hidden where the flat nav shows and works on phones', async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 })
    await page.goto('/')
    await expect(page.getByRole('button', { name: 'Open menu' })).toBeHidden()
    await expect(page.locator('#primary-menu a').first()).toBeVisible()
    await page.setViewportSize({ width: 390, height: 844 })
    await page.goto('/')
    const pill = page.getByRole('button', { name: 'Open menu' })
    await expect(pill).toBeVisible()
    await expect(page.locator('#primary-menu a').first()).toBeHidden()
    await pill.click()
    await expect(page.locator('#primary-menu a').first()).toBeVisible()
  })
})

test.describe('empty states', () => {
  test('a sold page with no filters never says "No properties match your search"', async ({ page }) => {
    await page.route('**/api/properties?*status=sold*', (r) => r.fulfill({ json: { items: [], total: 0, page: 1, pageSize: 12, totalPages: 0 } }))
    await page.goto('/sold')
    await expect(page.getByRole('heading', { name: 'No sold results yet.' })).toBeVisible()
    await expect(page.getByText('No properties match your search.')).toHaveCount(0)
  })
})

test.describe('Menu pill stays put when the menu opens', () => {
  for (const w of [390, 768, 920]) {
    test(`at ${w}px`, async ({ page }) => {
      await page.setViewportSize({ width: w, height: 900 })
      for (const path of ['/', '/buy', '/contact']) {
        await page.goto(path)
        const pill = page.getByRole('button', { name: 'Open menu' })
        const before = await pill.boundingBox()
        await pill.click()
        const open = page.getByRole('button', { name: 'Close menu' })
        await expect(open).toHaveAttribute('aria-expanded', 'true')
        const after = await open.boundingBox()
        expect(after, `${path} pill moved`).toEqual(before)
        await expect(page.locator('#primary-menu a').first()).toBeVisible()
        const list = await page.locator('#primary-menu').boundingBox()
        expect(list!.y).toBeGreaterThanOrEqual(before!.y + before!.height - 1)
        await open.click()
        await expect(page.getByRole('button', { name: 'Open menu' })).toHaveAttribute('aria-expanded', 'false')
      }
    })
  }
})

test.describe('grey palette (no blue chrome)', () => {
  test('header, filter card, buttons, links, footer and cards are neutral', async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 900 })
    await page.goto('/buy')
    await expect(page.locator('.filter-card')).toBeVisible()
    const checks: [string, 'backgroundColor' | 'color' | 'borderTopColor'][] = [
      ['.filter-card', 'backgroundColor'], ['.filter-card .search-button, .filter-card button[type=submit]', 'backgroundColor'],
      ['.site-footer', 'backgroundColor'], ['.site-header', 'color'], ['.eyebrow', 'color'],
    ]
    for (const [sel, prop] of checks) {
      if (await page.locator(sel).count()) expect(isBlue(await rgb(page, sel, prop)), `${sel} ${prop}`).toBe(false)
    }
    await page.goto('/')
    for (const [sel, prop] of [['.shortcut-card', 'backgroundColor'], ['.shortcut-card.highlight', 'backgroundColor'], ['.shortcut-card strong', 'color'], ['.section-heading h2', 'color'], ['.agent-card .agent-email, .agent-email', 'backgroundColor'], ['.hero-search-card', 'backgroundColor']] as const) {
      if (await page.locator(sel).count()) expect(isBlue(await rgb(page, sel, prop)), `${sel} ${prop}`).toBe(false)
    }
    const i = await ids()
    await page.goto(`/property/${i.sale}`)
    for (const sel of ['.detail-agent .btn-primary', '.detail-page a', '.stage-band', '.stage-panel']) {
      if (await page.locator(sel).count()) {
        expect(isBlue(await rgb(page, sel, 'color')), `${sel} colour`).toBe(false)
        expect(isBlue(await rgb(page, sel, 'backgroundColor')), `${sel} background`).toBe(false)
      }
    }
  })
})
