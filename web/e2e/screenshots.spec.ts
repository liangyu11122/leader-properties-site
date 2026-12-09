import { mkdirSync } from 'node:fs'
import { join } from 'node:path'
import { ids, signIn, test } from './helpers'

// Not part of the normal run: SHOTS_DIR=<folder> npx playwright test screenshots --project=chromium
const dir = process.env.SHOTS_DIR
test.skip(!dir, 'set SHOTS_DIR to take review screenshots')

for (const [w, h] of [[390, 844], [768, 1024], [1440, 900]]) {
  test(`screenshots ${w}`, async ({ page }) => {
    mkdirSync(dir!, { recursive: true })
    const i = await ids()
    await page.setViewportSize({ width: w, height: h })
    const shot = async (name: string, path: string, full = false) => {
      await page.goto(path)
      await page.waitForLoadState('networkidle', { timeout: 15_000 }).catch(() => undefined)
      await page.screenshot({ path: join(dir!, `${name}-${w}.png`), fullPage: full })
    }
    await shot('home', '/')
    await shot('buy', '/buy')
    await shot('detail', `/property/${i.rent}`)
    await shot('apply', `/property/${i.rent}/apply`, true)
    // The test API has enrichment disabled, so show a stubbed (sample) result.
    const p = (id: string, category: string, label: string, name: string, d: number, dLat: number, dLng: number, extra: object = {}) =>
      ({ id, category, subcategory: category, label, name, distanceM: d, walkMinutes: Math.round(d / 62), lat: -33.8786 + dLat, lng: 151.0831 + dLng, inCatchment: false, sector: null, level: null, yearRange: null, gender: null, source: 'OpenStreetMap', detail: null, ...extra })
    await page.route(`**/api/properties/${i.sale}/nearby`, (route) => route.fulfill({
      json: {
        available: true, addressHidden: false, hiddenByAgent: false, status: 'ready', lat: -33.8786, lng: 151.0831,
        groups: [
          { category: 'schools', label: 'School Catchment Zones', items: [p('s0', 'schools', 'Primary school', 'Sample Public School', 420, 0.003, 0.002, { inCatchment: true, sector: 'Government', level: 'Primary', yearRange: 'K-6' }), p('s1', 'schools', 'High school', 'Sample High School', 980, -0.006, 0.004, { sector: 'Government', level: 'Secondary' })] },
          { category: 'transport', label: 'Transport', items: [p('t0', 'transport', 'Train station', 'Sample Station', 650, 0.004, -0.004)] },
          { category: 'parks', label: 'Parks', items: [p('k0', 'parks', 'Park', 'Sample Park', 300, -0.002, -0.002)] },
        ],
        map: { tileUrl: 'https://tiles.example.test/{z}/{x}/{y}.png', attribution: '&copy; OpenStreetMap contributors' },
        attributions: ['Sample data for review screenshots'], disclaimer: 'Distances are straight-line and approximate.',
      },
    }))
    await page.goto(`/property/${i.sale}`)
    const schools = page.locator('.nearby-block')
    await schools.waitFor({ timeout: 15_000 }).catch(() => undefined)
    if (await schools.count()) { await schools.scrollIntoViewIfNeeded(); await page.waitForTimeout(800); await schools.screenshot({ path: join(dir!, `nearby-${w}.png`) }) }
    await signIn(page)
    await shot('admin', '/admin')
  })
}
