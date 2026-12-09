import type { Page } from '@playwright/test'
import { expect, ids, test } from './helpers'

// Nothing inside the info panel may be cut off: every descendant ends inside the panel, and preview thumbnails are all-or-nothing.
const WIDTHS = [1100, 1150, 1200, 1240, 1280, 1366, 1440]
const LONG = {
  headline: 'An exceptionally spacious and beautifully presented family residence in a quiet, tree-lined street close to everything you need',
  priceText: 'Auction Saturday on site unless sold prior - guide $1,850,000 to $2,000,000 negotiable',
}

async function panelProblems(page: Page) {
  return page.evaluate(() => {
    const panel = document.querySelector('.stage-panel') as HTMLElement
    const pb = panel.getBoundingClientRect()
    const bad: string[] = []
    for (const el of panel.querySelectorAll('*')) {
      const r = el.getBoundingClientRect()
      if (!r.width || !r.height) continue
      const name = `${el.tagName.toLowerCase()}.${(el as HTMLElement).className}`
      if (r.bottom > pb.bottom + 0.5) bad.push(`${name} ends ${Math.round(r.bottom - pb.bottom)}px below the panel`)
      if (r.right > pb.right + 0.5) bad.push(`${name} ends ${Math.round(r.right - pb.right)}px right of the panel`)
    }
    return { bad, thumbs: document.querySelectorAll('.stage-panel .stage-preview').length, panelHeight: Math.round(pb.height) }
  })
}

async function open(page: Page, id: number, width: number, longText = false) {
  await page.setViewportSize({ width, height: 900 })
  if (longText) {
    await page.route(new RegExp(`/api/properties/${id}(\\?.*)?$`), async (route) => {
      const res = await route.fetch()
      const body = await res.json()
      body.headline = LONG.headline
      body.priceText = LONG.priceText
      body.inspections = [0, 1, 2].map((d) => ({ start: `2030-03-0${d + 1}T10:00:00`, end: `2030-03-0${d + 1}T10:45:00` }))
      body.nextInspectionStart = body.inspections[0].start
      body.nextInspectionEnd = body.inspections[0].end
      // Enough photos for a full 2x2 preview grid
      while (body.images.length < 6) { body.images.push(body.images[0]); body.imageThumbs.push(body.imageThumbs[0]) }
      await route.fulfill({ response: res, json: body })
    })
  }
  await page.goto(`/property/${id}`)
  await expect(page.locator('.stage-panel')).toBeVisible()
  await expect(page.locator('.stage-slot.is-centre img').first()).toBeVisible()
  await page.waitForTimeout(400)
}

for (const kind of ['sale', 'rent', 'stress'] as const) {
  for (const width of WIDTHS) {
    test(`${kind} listing: the info panel clips nothing at ${width}px`, async ({ page }) => {
      await open(page, (await ids())[kind], width)
      const r = await panelProblems(page)
      expect(r.bad, `panel ${r.panelHeight}px, ${r.thumbs} thumbnails`).toEqual([])
      expect([0, 2, 4]).toContain(r.thumbs)
    })
  }
}

for (const kind of ['sale', 'rent'] as const) {
  for (const width of WIDTHS) {
    test(`${kind} listing with a long title, long price text, many inspections and 6 photos clips nothing at ${width}px`, async ({ page }) => {
      await open(page, (await ids())[kind], width, true)
      const r = await panelProblems(page)
      expect(r.bad, `panel ${r.panelHeight}px, ${r.thumbs} thumbnails`).toEqual([])
      expect([0, 2, 4]).toContain(r.thumbs)
    })
  }
}
