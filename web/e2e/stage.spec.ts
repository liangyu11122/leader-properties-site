import type { Page } from '@playwright/test'
import { API, expect, ids, test } from './helpers'

// Steam-style photo stage on the property page: vivid centre, grey neighbours, sharp (never upscaled) photos, no overflow,
// and an info panel that never overlaps anything. Timers are driven with page.clock; CSS transitions run in real time.

const WIDTHS = [[390, 844], [768, 1024], [1280, 800], [1920, 1080], [2560, 1300]] as const

interface Box { w: number; h: number; nw: number; nh: number; left: number; top: number; right: number; bottom: number }

async function measure(page: Page, selector: string): Promise<Box[]> {
  return page.locator(selector).evaluateAll((imgs) => (imgs as HTMLImageElement[]).filter((i) => i.complete && i.naturalWidth > 0).map((i) => {
    const r = i.getBoundingClientRect()
    return { w: r.width, h: r.height, nw: i.naturalWidth, nh: i.naturalHeight, left: r.left, top: r.top, right: r.right, bottom: r.bottom }
  }))
}
// Cover crops at most the overflow of the frame; contain shows everything. Either way the pixels must not be stretched.
const notUpscaled = (b: Box) => b.nw > 0 && b.w <= b.nw + 1 && b.h <= b.nh + 1

const slotImg = (off: number) => `.stage-slot[data-off="${off}"] img`

/** The layout moves while photos load and while the row slides; wait until the stage has stopped moving. */
async function settled(page: Page) {
  let last = ''
  let same = 0
  // Three identical readings in a row (about 750ms, longer than the 700ms slide): a stalled runner can repeat a reading mid-transition.
  await expect.poll(async () => {
    const now = await page.locator('.stage-slot').evaluateAll((l) => l.map((s) => {
      const r = s.querySelector('.stage-frame')!.getBoundingClientRect()
      return `${s.getAttribute('data-off')}:${Math.round(r.left)},${Math.round(r.width)}`
    }).join('|'))
    same = now === last ? same + 1 : 0
    last = now
    return same >= 3
  }, { message: 'stage stops moving', intervals: [250], timeout: 20_000 }).toBe(true)
}

/** Waits until the centre and both neighbours are on screen and decoded (which also arms the auto-advance timer). */
async function ready(page: Page) {
  for (const off of [-1, 0, 1]) {
    await expect.poll(() => page.locator(slotImg(off)).evaluate((e) => (e as HTMLImageElement).complete && (e as HTMLImageElement).naturalWidth > 0).catch(() => false), { message: `slot ${off} loaded` }).toBe(true)
  }
  await settled(page)
}

/** Holds the carousel still (the visitor pressing pause) so geometry and colour can be measured. */
async function calm(page: Page) {
  await ready(page)
  const pause = page.getByRole('button', { name: 'Pause slideshow' })
  if (await pause.count()) await pause.click()
  await away(page)
  await settled(page)
}

async function filterOf(page: Page, selector: string) {
  const f = await page.locator(selector).first().evaluate((e) => getComputedStyle(e).filter)
  const num = (fn: string) => Number(new RegExp(`${fn}\\(([\\d.]+)`).exec(f)?.[1] ?? NaN)
  return { gray: num('grayscale'), bright: num('brightness'), raw: f }
}

/** A point on the visible sliver of a side photo that really hits the photo (not an arrow button or something above it). */
async function sliverPoint(page: Page, off: number) {
  return page.locator(`.stage-slot[data-off="${off}"] .stage-frame`).evaluate((e) => {
    const r = e.getBoundingClientRect()
    const left = Math.max(r.left, 0), right = Math.min(r.right, innerWidth)
    const photo = e.querySelector('.stage-photo')!
    for (const fy of [0.1, 0.9, 0.25, 0.75, 0.4, 0.6]) {
      for (const fx of [0.5, 0.25, 0.75]) {
        const x = left + (right - left) * fx, y = r.top + r.height * fy
        if (y < 0 || y > innerHeight) continue
        const hit = document.elementFromPoint(x, y)
        if (hit && photo.contains(hit)) return { x, y, width: right - left }
      }
    }
    return { x: (left + right) / 2, y: r.top + 24, width: right - left }
  })
}

const counter = async (page: Page) => Number((await page.locator('.stage-count').textContent())!.split('/')[0])
/** Pointer to the header: scrolled to the top, well outside the full-width stage band. */
const away = async (page: Page) => { await page.evaluate(() => scrollTo(0, 0)); await page.mouse.move(5, 5) }
/** Real time (the page clock is faked): lets React arm its timer before the fake clock is moved on. */
const settleReact = () => new Promise<void>((ok) => setTimeout(ok, 250))
const noOverflow = (page: Page) => page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)

/** Serves a copy of the sale listing that has only `n` photos. */
async function withPhotos(page: Page, n: number) {
  const i = await ids()
  await page.route(new RegExp(`/api/properties/${i.stress}(\\?.*)?$`), async (route) => {
    const res = await route.fetch()
    const j = await res.json()
    j.images = j.images.slice(0, n)
    j.imageThumbs = j.imageThumbs.slice(0, n)
    await route.fulfill({ response: res, json: j })
  })
  return i.stress
}

/** Serves the stress listing with every slot using its largest photo, so sizes can be compared like for like. */
async function uniformPhotos(page: Page) {
  const i = await ids()
  const res = await page.request.get(`${API}/api/properties/${i.stress}`)
  const j = await res.json()
  await page.goto('/')
  const widths: number[] = await page.evaluate((urls: string[]) => Promise.all(urls.map((u) => new Promise<number>((ok) => {
    const im = new Image()
    im.onload = () => ok(im.naturalWidth)
    im.onerror = () => ok(0)
    im.src = u
  }))), j.images)
  const big = j.images[widths.indexOf(Math.max(...widths))] as string
  await page.route(new RegExp(`/api/properties/${i.stress}(\\?.*)?$`), async (route) => {
    const r = await route.fetch()
    const body = await r.json()
    body.images = body.images.map((_: string, k: number) => `${big}?n=${k}`)
    await route.fulfill({ response: r, json: body })
  })
  return i.stress
}

test.describe('stage carousel look', () => {
  for (const [w, h] of WIDTHS) {
    test(`mixed-size photos are never drawn above their natural size at ${w}px`, async ({ page }) => {
      const i = await ids()
      await page.setViewportSize({ width: w, height: h })
      await page.goto(`/property/${i.stress}`)
      await calm(page)
      const shown = await measure(page, '.stage-photo img')
      expect(shown.length).toBeGreaterThanOrEqual(3)
      for (const off of [-1, 1]) expect((await sliverPoint(page, off)).width, `neighbour ${off} is on screen`).toBeGreaterThanOrEqual(24)
      for (const m of shown) expect(notUpscaled(m), `stage photo ${JSON.stringify(m)}`).toBe(true)
      for (const m of await measure(page, '.stage-preview img')) expect(notUpscaled(m), `preview ${JSON.stringify(m)}`).toBe(true)
      expect(await noOverflow(page)).toBe(true)
    })
  }

  for (const [w, h] of WIDTHS) {
    test(`vivid centre, grey clipped neighbours, sharp photos at ${w}px`, async ({ page }) => {
      const id = await uniformPhotos(page)
      await page.setViewportSize({ width: w, height: h })
      await page.goto(`/property/${id}`)
      await expect(page.getByRole('region', { name: /^Photos of / })).toBeVisible()
      await calm(page)

      const centre = await page.locator('.stage-slot.is-centre .stage-frame').evaluate((e) => e.getBoundingClientRect().width)
      for (const off of [-1, 1]) {
        const s = await sliverPoint(page, off)
        expect(s.width, `neighbour ${off} sliver`).toBeGreaterThanOrEqual(w <= 480 ? 24 : w < 1000 ? 48 : 80)
        const side = await page.locator(`.stage-slot[data-off="${off}"] .stage-frame`).evaluate((e) => e.getBoundingClientRect().width)
        expect(side, 'neighbour is smaller than the centre').toBeLessThan(centre)
      }
      // clipped by the band: nothing scrolls sideways
      expect(await noOverflow(page)).toBe(true)

      // the centre is full colour, the neighbours grey and dim
      await expect.poll(async () => (await filterOf(page, slotImg(1))).gray).toBeCloseTo(1, 1)
      const vivid = await filterOf(page, slotImg(0))
      const rest = await filterOf(page, slotImg(1))
      expect(vivid.gray, vivid.raw).toBeLessThan(0.1)
      expect(vivid.bright).toBeGreaterThanOrEqual(0.95)
      expect(rest.bright, rest.raw).toBeLessThan(0.6)
      expect(await page.locator('.stage-slot img').evaluateAll((l) => l.every((e) => !/blur/.test(getComputedStyle(e).filter)))).toBe(true)

      // sharpness: nothing is drawn above its natural size, the centre keeps a 3:2 frame
      for (const m of await measure(page, '.stage-photo img')) expect(notUpscaled(m), `stage photo ${JSON.stringify(m)}`).toBe(true)
      for (const m of await measure(page, '.stage-preview img')) expect(notUpscaled(m), `preview ${JSON.stringify(m)}`).toBe(true)
      const frame = await page.locator('.stage-slot.is-centre .stage-frame').evaluate((e) => { const r = e.getBoundingClientRect(); return { w: r.width, h: r.height } })
      expect(Math.abs(frame.h - frame.w / 1.5), 'centre keeps its 3:2 shape').toBeLessThan(2)
      expect(frame.w).toBeGreaterThan(Math.min(w * 0.5, 280))
    })

    test(`hover brings a side photo part-way back to colour at ${w}px`, async ({ page }) => {
      const id = await uniformPhotos(page)
      await page.setViewportSize({ width: w, height: h })
      await page.goto(`/property/${id}`)
      await calm(page)
      await expect.poll(async () => (await filterOf(page, slotImg(1))).gray).toBeCloseTo(1, 1)
      const rest = await filterOf(page, slotImg(1))
      const vivid = await filterOf(page, slotImg(0))
      const p = await sliverPoint(page, 1)
      await page.mouse.move(p.x, p.y)
      await expect.poll(async () => (await filterOf(page, slotImg(1))).gray, { message: 'hover settles' }).toBeCloseTo(0.35, 1)
      const hover = await filterOf(page, slotImg(1))
      expect(hover.gray).toBeLessThan(rest.gray)
      expect(hover.gray).toBeGreaterThan(vivid.gray)
      expect(hover.bright).toBeGreaterThan(rest.bright)
      expect(hover.bright).toBeLessThan(vivid.bright)
      expect(await page.locator('.stage-slot[data-off="1"] .stage-photo').evaluate((e) => getComputedStyle(e).cursor)).toBe('pointer')
    })
  }

  for (const w of [1100, 1180, 1280, 1920, 2560]) {
    test(`the info panel is as tall as the photo and overlaps nothing at ${w}px`, async ({ page }) => {
      const id = await uniformPhotos(page)
      await page.setViewportSize({ width: w, height: 1000 })
      await page.goto(`/property/${id}`)
      await calm(page)
      const r = await page.evaluate(() => {
        const box = (e: Element) => { const b = e.getBoundingClientRect(); return { l: b.left, t: b.top, r: b.right, b: b.bottom } }
        const panel = document.querySelector('.stage-panel')!
        const photos = document.querySelector('.stage-photos')!
        const kids = Array.from(panel.children).map(box)
        const cp = box(panel)
        const overlaps: string[] = []
        kids.forEach((a, n) => kids.slice(n + 1).forEach((b, m) => { if (a.b > b.t + 1 && a.t < b.b - 1) overlaps.push(`${n}/${n + 1 + m}`) }))
        const outside = kids.filter((k) => k.b > cp.b + 1 || k.r > cp.r + 1).length
        return { panel: cp, photos: box(photos), overlaps, outside, scrollW: document.documentElement.scrollWidth }
      })
      expect(r.panel.l, 'panel sits right of the photo').toBeGreaterThanOrEqual(r.photos.r - 1)
      expect(Math.abs((r.panel.b - r.panel.t) - (r.photos.b - r.photos.t)), 'same height as the photo').toBeLessThan(2)
      expect(r.overlaps, 'panel blocks do not overlap').toEqual([])
      expect(r.outside, 'nothing spills out of the panel').toBe(0)
      expect(r.scrollW).toBeLessThanOrEqual(w)
      // and the grey right neighbour starts after the panel
      const right = await sliverPoint(page, 1)
      expect(right.x).toBeGreaterThan(r.panel.r)
    })
  }

  test('on phones there is no side panel and the arrows sit on the photo edges', async ({ page }) => {
    const id = await uniformPhotos(page)
    await page.setViewportSize({ width: 390, height: 844 })
    await page.goto(`/property/${id}`)
    await ready(page)
    await expect(page.locator('.stage-panel')).toHaveCount(0)
    const photo = await page.locator('.stage-slot.is-centre .stage-frame').boundingBox()
    for (const name of ['Previous photo', 'Next photo']) {
      const a = (await page.getByRole('button', { name, exact: true }).boundingBox())!
      expect(a.x).toBeGreaterThanOrEqual(photo!.x - 1)
      expect(a.x + a.width).toBeLessThanOrEqual(photo!.x + photo!.width + 1)
    }
  })
})

test.describe('stage carousel behaviour', () => {
  const interval = 5800 + 700 + 300

  test('auto-advances, loops, and the pause button holds the photo', async ({ page }) => {
    const i = await ids()
    await page.setViewportSize({ width: 1280, height: 900 })
    await page.clock.install()
    await page.goto(`/property/${i.stress}`)
    await ready(page)
    await away(page)
    expect(await counter(page)).toBe(1)
    await page.clock.runFor(interval)
    await expect.poll(() => counter(page)).toBe(2)
    await ready(page)
    await page.getByRole('button', { name: 'Pause slideshow' }).click()
    await away(page)
    await page.clock.runFor(30000)
    expect(await counter(page)).toBe(2)
    await expect(page.getByRole('button', { name: 'Play slideshow' })).toBeVisible()
    await expect(page.locator('.stage-photos')).toHaveAttribute('aria-live', 'polite')
  })

  test('hovering the stage pauses it and leaving resumes it', async ({ page }) => {
    const i = await ids()
    await page.setViewportSize({ width: 1280, height: 900 })
    await page.clock.install()
    await page.goto(`/property/${i.stress}`)
    await ready(page)
    const box = (await page.locator('.stage-slot.is-centre .stage-frame').boundingBox())!
    await page.mouse.move(box.x + box.width / 2, box.y + 40)
    await page.clock.runFor(30000)
    expect(await counter(page)).toBe(1)
    await away(page)
    await page.clock.runFor(interval)
    await expect.poll(() => counter(page)).toBe(2)
  })

  test('clicking a grey side photo makes it the centre (both sides)', async ({ page }) => {
    const i = await ids()
    await page.setViewportSize({ width: 1280, height: 900 })
    await page.goto(`/property/${i.stress}`)
    await calm(page)
    const p = await sliverPoint(page, 1)
    await page.mouse.click(p.x, p.y)
    await expect.poll(() => counter(page)).toBe(2)
    await settled(page)
    const q = await sliverPoint(page, -1)
    await page.mouse.click(q.x, q.y)
    await expect.poll(() => counter(page)).toBe(1)
  })

  test('keys, dots and the panel previews move the stage; the first photo loops back to the last', async ({ page }) => {
    const i = await ids()
    await page.setViewportSize({ width: 1280, height: 900 })
    await page.goto(`/property/${i.stress}`)
    await calm(page)
    await page.getByRole('button', { name: 'Next photo', exact: true }).focus()
    await page.keyboard.press('ArrowRight')
    await expect.poll(() => counter(page)).toBe(2)
    await page.keyboard.press('ArrowLeft')
    await page.keyboard.press('ArrowLeft')
    const total = Number((await page.locator('.stage-count').textContent())!.split('/')[1])
    await expect.poll(() => counter(page)).toBe(total)
    await settled(page)
    await page.locator('.stage-preview').nth(1).click()
    await expect.poll(() => counter(page)).toBe(2)
    await expect(page.locator('.stage-dot[aria-current="true"]')).toHaveCount(1)
  })

  test('under reduced motion it does not auto-advance and has no play / pause', async ({ page }) => {
    const i = await ids()
    await page.emulateMedia({ reducedMotion: 'reduce' })
    await page.setViewportSize({ width: 1280, height: 900 })
    await page.clock.install()
    await page.goto(`/property/${i.stress}`)
    await ready(page)
    await page.clock.runFor(60000)
    expect(await counter(page)).toBe(1)
    await expect(page.getByRole('button', { name: /slideshow/i })).toHaveCount(0)
    await page.getByRole('button', { name: 'Next photo', exact: true }).click()
    await expect.poll(() => counter(page)).toBe(2)
  })

  test('swiping the stage moves it', async ({ page, browserName }) => {
    test.skip(browserName !== 'chromium', 'touch events are dispatched through CDP')
    const i = await ids()
    await page.setViewportSize({ width: 390, height: 844 })
    await page.goto(`/property/${i.stress}`)
    await calm(page)
    await page.locator('.stage-photos').evaluate((el) => {
      const r = el.getBoundingClientRect()
      const mk = (type: string, x: number) => el.dispatchEvent(new TouchEvent(type, {
        bubbles: true, cancelable: true,
        touches: type === 'touchend' ? [] : [new Touch({ identifier: 1, target: el, clientX: x, clientY: r.top + 40 })],
        changedTouches: [new Touch({ identifier: 1, target: el, clientX: x, clientY: r.top + 40 })],
      }))
      mk('touchstart', r.left + r.width - 20); mk('touchend', r.left + 20)
    })
    await expect.poll(() => counter(page)).toBe(2)
  })

  test.describe('click focus does not freeze it, keyboard focus does', () => {
    // WebKit does not focus buttons on click, so this only means something in Chromium and Firefox.
    test.beforeEach(({ browserName }) => { test.skip(browserName === 'webkit', 'Safari does not focus buttons on click') })

    async function start(page: Page) {
      const i = await ids()
      await page.setViewportSize({ width: 1440, height: 900 })
      await page.clock.install()
      await page.goto(`/property/${i.stress}`)
      await ready(page)
    }
    const park = away

    test('click Next, move the mouse away: it keeps going although the button is still focused', async ({ page }) => {
      await start(page)
      await page.getByRole('button', { name: 'Next photo', exact: true }).click()
      await expect.poll(() => counter(page)).toBe(2)
      await park(page)
      await expect.poll(() => page.evaluate(() => document.activeElement?.getAttribute('aria-label'))).toBe('Next photo')
      await ready(page)
      await settleReact()
      await page.clock.runFor(interval)
      await expect.poll(() => counter(page)).toBe(3)
    })

    test('Pause, then Play, then mouse away advances again', async ({ page }) => {
      await start(page)
      await page.getByRole('button', { name: 'Pause slideshow' }).click()
      await page.getByRole('button', { name: 'Play slideshow' }).click()
      await expect(page.getByRole('button', { name: 'Pause slideshow' })).toBeVisible()
      await park(page)
      await settleReact()
      await page.clock.runFor(interval)
      await expect.poll(() => counter(page)).toBe(2)
    })

    test('keyboard focus on a control pauses', async ({ page }) => {
      await start(page)
      await page.locator('.stage-play').focus()
      await page.keyboard.press('Shift+Tab')
      await page.keyboard.press('Tab')
      await expect.poll(() => page.evaluate(() => document.activeElement?.matches(':focus-visible'))).toBe(true)
      await park(page)
      await page.clock.runFor(30000)
      expect(await counter(page)).toBe(1)
    })
  })
})

test.describe('stage carousel photos', () => {
  for (const [w, h] of WIDTHS) {
    test(`lightbox shows the whole photo, never above natural size, at ${w}px`, async ({ page }) => {
      const i = await ids()
      await page.setViewportSize({ width: w, height: h })
      await page.goto(`/property/${i.stress}`)
      const stage = page.getByRole('region', { name: /^Photos of / })
      await expect(stage).toBeVisible()
      await calm(page)
      await stage.getByRole('button', { name: 'View photo full size' }).click()
      const box = page.locator('dialog.lightbox[open] img')
      await expect(box).toBeVisible()
      await expect.poll(() => box.evaluate((e) => (e as HTMLImageElement).complete && (e as HTMLImageElement).naturalWidth > 0)).toBe(true)
      const [l] = await measure(page, 'dialog.lightbox[open] img')
      expect(notUpscaled(l), `lightbox photo ${JSON.stringify(l)}`).toBe(true)
      expect(Math.abs(l.w / l.h - l.nw / l.nh), 'shown whole, not cropped or stretched').toBeLessThan(0.02)
      expect(l.left).toBeGreaterThanOrEqual(-0.5)
      expect(l.top).toBeGreaterThanOrEqual(-0.5)
      expect(l.right).toBeLessThanOrEqual(w + 0.5)
      expect(l.bottom).toBeLessThanOrEqual(h + 0.5)
      expect(await noOverflow(page)).toBe(true)
      const before = await box.getAttribute('src')
      await page.keyboard.press('ArrowRight')
      await expect(box).not.toHaveAttribute('src', before ?? '')
      await page.keyboard.press('Escape')
      await expect(page.locator('dialog.lightbox[open]')).toHaveCount(0)
      await expect.poll(() => counter(page)).toBe(2)
    })
  }

  test('a listing with one photo shows it alone, with no neighbours, arrows or dots, and the lightbox still opens', async ({ page }) => {
    const id = await withPhotos(page, 1)
    await page.goto(`/property/${id}`)
    const stage = page.getByRole('region', { name: /^Photos of / })
    await expect(stage).toBeVisible()
    await expect(page.locator('.stage-slot')).toHaveCount(1)
    await expect(stage.getByRole('button', { name: /Previous photo|Next photo|Pause slideshow|Show photo/ })).toHaveCount(0)
    await stage.getByRole('button', { name: 'View photo full size' }).click()
    await expect(page.locator('dialog.lightbox[open] img')).toBeVisible()
    await page.keyboard.press('Escape')
    await expect(page.locator('dialog.lightbox[open]')).toHaveCount(0)
  })

  test('a listing with two photos shows the other photo on one side only', async ({ page }) => {
    const id = await withPhotos(page, 2)
    await page.setViewportSize({ width: 1280, height: 900 })
    await page.goto(`/property/${id}`)
    await expect(page.locator('.stage-slot')).toHaveCount(2)
    await expect(page.locator('.stage-slot[data-off="1"]')).toHaveCount(1)
    await expect(page.getByRole('button', { name: 'Previous photo', exact: true })).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'Next photo', exact: true })).toHaveCount(1)
  })
})
