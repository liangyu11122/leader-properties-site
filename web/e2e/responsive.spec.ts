import { expect, ids, scrollThrough, signIn, test, VIEWPORTS, watch } from './helpers'

// Every route at every viewport: no horizontal scroll, no console errors, no failed requests, no broken images.
// Runs in chromium, firefox and webkit (see playwright.config.ts).

const notFoundConsole = /404 \(Not Found\)|status of 404|Failed to load resource.*404/

for (const vp of VIEWPORTS) {
  test.describe(`responsive ${vp.name}`, () => {
    test.use({ viewport: { width: vp.width, height: vp.height } })

    const routes = async () => {
      const i = await ids()
      return [
        ['/', 'Latest properties'],
        ['/buy', null], ['/rent', null], ['/sold', null], ['/agents', null], ['/contact', null], ['/suburbs', null],
        [`/suburb/${i.suburb}`, null],
        [`/property/${i.sale}`, null], [`/property/${i.rent}`, null], [`/property/${i.stress}`, null],
        [`/property/${i.rent}/apply`, null],
        ['/privacy', null], ['/about', null], ['/staff-login', null],
        ['/no/such/page', null], ['/property/99999', null],
      ] as [string, string | null][]
    }

    test('public routes', async ({ page }) => {
      test.setTimeout(180_000)
      const problems: string[] = []
      for (const [path] of await routes()) {
        const w = watch(page)
        await page.goto(path)
        await expect(page.locator('main')).toBeVisible()
        await page.waitForLoadState('networkidle')
        if (!(await page.locator('main h1, main h2').first().isVisible())) problems.push(`${path}: no visible heading`)
        await scrollThrough(page)
        await page.waitForLoadState('networkidle', { timeout: 15_000 }).catch(() => undefined) // lazy gallery thumbs can keep WebKit busy; broken images are still checked below
        const r = await w.result(notFoundConsole)
        if (r.overflow) problems.push(`${path}: horizontal overflow: ${r.overflow}`)
        if (r.consoleErrors.length) problems.push(`${path}: console: ${r.consoleErrors.join(' | ')}`)
        if (r.failedRequests.length) problems.push(`${path}: requests: ${r.failedRequests.join(' | ')}`)
        if (r.brokenImages.length) problems.push(`${path}: broken images: ${r.brokenImages.slice(0, 3).join(' | ')}`)
        page.removeAllListeners('console'); page.removeAllListeners('pageerror'); page.removeAllListeners('requestfailed'); page.removeAllListeners('response')
      }
      expect(problems, problems.join('\n')).toEqual([])
    })

    test('admin pages while signed in', async ({ page }) => {
      await signIn(page)
      const w = watch(page)
      const problems: string[] = []
      for (const path of ['/admin', `/property/${(await ids()).rent}`, '/buy']) {
        await page.goto(path)
        await expect(page.locator('main')).toBeVisible()
        await page.waitForLoadState('networkidle')
        const r = await w.result()
        if (r.overflow) problems.push(`${path}: horizontal overflow: ${r.overflow}`)
      }
      const r = await w.result()
      if (r.consoleErrors.length) problems.push(`console: ${r.consoleErrors.join(' | ')}`)
      expect(problems, problems.join('\n')).toEqual([])
    })

    test('form controls are >=16px and tap targets >=44px on phones', async ({ page }) => {
      test.skip(vp.width > 768, 'phone/tablet rule')
      const i = await ids()
      const problems: string[] = []
      for (const path of ['/buy', '/contact', '/staff-login', `/property/${i.rent}`, `/property/${i.rent}/apply`, '/suburbs']) {
        await page.goto(path)
        await page.waitForLoadState('networkidle')
        const filters = page.getByRole('button', { name: /^(Hide )?Filters/ })
        if (await filters.isVisible().catch(() => false)) await filters.click()
        const bad = await page.evaluate(() => {
          const out: string[] = []
          const sel = 'button, .btn, select, textarea, input:not([type=checkbox]):not([type=radio]):not([type=file]), label.check'
          for (const e of Array.from(document.querySelectorAll<HTMLElement>(sel))) {
            const r = e.getBoundingClientRect()
            if (r.width < 2 || r.height < 2 || e.closest('.visually-hidden, [hidden]')) continue
            const name = `${e.tagName.toLowerCase()}.${String(e.className).split(' ')[0]}`
            if (r.height < 43.5) out.push(`${name} is ${Math.round(r.height)}px tall`)
            if (e.matches('input, select, textarea') && parseFloat(getComputedStyle(e).fontSize) < 16) out.push(`${name} font ${getComputedStyle(e).fontSize}`)
          }
          return Array.from(new Set(out)).slice(0, 6)
        })
        if (bad.length) problems.push(`${path}: ${bad.join('; ')}`)
      }
      expect(problems, problems.join('\n')).toEqual([])
    })

    test('what is around: map and place cards fit the viewport', async ({ page }) => {
      const i = await ids()
      const item = (id: string, category: string, name: string, d: number) => ({
        id, category, subcategory: category, label: 'A rather long place type label', name, distanceM: 400, walkMinutes: 7, lat: -33.8786 + d, lng: 151.0831 + d,
        inCatchment: category === 'schools', sector: null, level: null, yearRange: 'Year K-6', gender: 'Co-ed', source: 'OpenStreetMap', detail: null,
      })
      const groups = ['schools', 'childcare', 'transport', 'shopping', 'parks', 'health', 'lifestyle'].map((c, n) => ({
        category: c, label: c, items: [item(`${c}1`, c, `A very long place name that must wrap nicely on a phone ${c}`, 0.001 * n), item(`${c}2`, c, `Second ${c}`, -0.001 * n)],
      }))
      await page.route(`**/api/properties/${i.sale}/nearby`, (route) => route.fulfill({ json: {
        available: true, addressHidden: false, hiddenByAgent: false, status: 'ready', lat: -33.8786, lng: 151.0831, groups,
        map: { tileUrl: 'https://tiles.example.test/{z}/{x}/{y}.png', attribution: '&copy; Stub' }, attributions: ['Stub attribution'], disclaimer: 'Stub disclaimer.' } }))
      await page.goto(`/property/${i.sale}`)
      const block = page.locator('.nearby-block')
      await block.scrollIntoViewIfNeeded()
      const map = block.locator('.leaflet-container')
      await expect(map).toBeVisible()
      const box = (await map.boundingBox())!
      expect(box.x).toBeGreaterThanOrEqual(-1)
      expect(box.x + box.width).toBeLessThanOrEqual(vp.width + 1)
      expect(box.height).toBeLessThanOrEqual(vp.height)
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
      if (vp.width <= 768) {
        for (const t of await block.getByRole('tab').all()) expect((await t.boundingBox())!.height).toBeGreaterThanOrEqual(43.5)
        await expect(block.getByRole('button', { name: /^A very long place name.*schools$/, exact: false }).first()).toBeVisible()
      }
    })

    test('mobile menu and enquiry modal fit the screen', async ({ page }) => {
      await page.goto('/')
      const menu = page.getByRole('button', { name: 'Open menu' })
      if (await menu.isVisible()) {
        await menu.click()
        const links = page.locator('#primary-menu a')
        await expect(links).toHaveCount(5)
        for (const a of await links.all()) {
          const box = await a.boundingBox()
          expect(box, 'menu link has a box').not.toBeNull()
          expect(box!.x).toBeGreaterThanOrEqual(0)
          expect(box!.x + box!.width).toBeLessThanOrEqual(vp.width + 1)
          expect(box!.height).toBeGreaterThanOrEqual(40)
        }
      }
      await page.goto(`/property/${(await ids()).sale}`)
      await page.getByRole('button', { name: /email agent/i }).first().click()
      const dialog = page.locator('dialog[open]').first()
      await expect(dialog).toBeVisible()
      const box = (await dialog.boundingBox())!
      expect(box.x).toBeGreaterThanOrEqual(-1)
      expect(box.x + box.width).toBeLessThanOrEqual(vp.width + 1)
      expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true)
    })
  })
}




