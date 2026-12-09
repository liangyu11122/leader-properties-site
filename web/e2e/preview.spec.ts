import { expect, test } from '@playwright/test'

// The read-only preview strip sits above the header; it must never cover the logo or the menu button.
for (const width of [320, 390, 768, 1280]) {
  test(`preview notice stays clear of the logo and menu button at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 })
    await page.route('**/api/site', async (route) => {
      const res = await route.fetch()
      const body = await res.json()
      await route.fulfill({ response: res, json: { ...body, previewReadOnly: true } })
    })
    await page.goto('/')
    const note = page.locator('.preview-notice')
    await expect(note).toBeVisible()
    const n = (await note.boundingBox())!
    expect(n.height).toBeLessThan(26)
    const brand = (await page.locator('.brand').first().boundingBox())!
    expect(brand.y).toBeGreaterThanOrEqual(n.y + n.height - 1)
    const pill = page.locator('.menu-pill')
    if (await pill.isVisible()) expect((await pill.boundingBox())!.y).toBeGreaterThanOrEqual(n.y + n.height - 1)
    expect(await page.evaluate(() => {
      const de = document.documentElement
      if (de.scrollWidth <= innerWidth) return null
      return `scrollWidth ${de.scrollWidth} > ${innerWidth}; wide: ` + Array.from(document.querySelectorAll('body *')).filter((e) => e.getBoundingClientRect().right > innerWidth + 1)
        .slice(0, 8).map((e) => `${e.tagName.toLowerCase()}.${String(e.className).split(' ')[0]}@${Math.round(e.getBoundingClientRect().right)}`).join(', ')
    })).toBeNull()
  })
}
