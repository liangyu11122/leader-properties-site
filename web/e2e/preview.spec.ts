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
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth)).toBe(true)
  })
}
