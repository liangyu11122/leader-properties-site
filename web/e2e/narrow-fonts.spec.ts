import { expect, test } from '@playwright/test'

// Fonts differ per OS (Linux CI falls back to wider ones than a Windows or Mac dev machine): 320px pages must still not scroll sideways.
for (const font of ['Verdana', 'DejaVu Sans', 'Courier New']) {
  test(`the home page does not scroll sideways at 320px with ${font}`, async ({ page }) => {
    await page.setViewportSize({ width: 320, height: 800 })
    await page.goto('/')
    await page.addStyleTag({ content: `*{font-family:'${font}' !important}` })
    await page.waitForTimeout(500)
    const overflow = await page.evaluate(() => {
      const de = document.documentElement
      if (de.scrollWidth <= innerWidth) return null
      return `scrollWidth ${de.scrollWidth}: ` + Array.from(document.querySelectorAll('body *')).filter((e) => e.getBoundingClientRect().right > innerWidth + 1)
        .slice(0, 10).map((e) => `${e.tagName.toLowerCase()}.${String(e.className).split(' ')[0]}@${Math.round(e.getBoundingClientRect().right)}`).join(', ')
    })
    expect(overflow).toBeNull()
  })
}
