/// <reference types="node" />
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { StageCarousel } from './StageCarousel'

const photos = (n: number) => Array.from({ length: n }, (_, i) => `/p/${i + 1}_l.jpg`)
const thumbs = (n: number) => Array.from({ length: n }, (_, i) => `/p/${i + 1}_t.jpg`)

// jsdom never loads images, so the tests decide what is "loaded" and how big each photo naturally is.
const natural: Record<string, [number, number]> = {}
const stageImgs = () => Array.from(document.querySelectorAll<HTMLImageElement>('.stage-photo img'))
const loadAll = () => stageImgs().forEach((i) => fireEvent.load(i))
async function settle() {
  for (let k = 0; k < 4; k++) await act(async () => { loadAll() })
}
const slot = (off: number) => document.querySelector<HTMLElement>(`.stage-slot[data-off="${off}"]`)
const srcAt = (off: number) => slot(off)?.querySelector('img')?.getAttribute('src') ?? null
const offsets = () => Array.from(document.querySelectorAll<HTMLElement>('.stage-slot')).map((s) => s.dataset.off)
const centre = () => srcAt(0)
const region = () => screen.getByRole('region')

function stubMedia({ reduced = false, wide = false } = {}) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: (reduced && query.includes('prefers-reduced-motion')) || (wide && query.includes('min-width')),
    media: query, addEventListener: () => {}, removeEventListener: () => {}, addListener: () => {}, removeListener: () => {}, onchange: null, dispatchEvent: () => false,
  }))
}

/** jsdom has no focus-visible semantics, so the test says which kind of focus it is simulating. */
function focusVisible(value: boolean) {
  const real = Element.prototype.matches
  vi.spyOn(Element.prototype, 'matches').mockImplementation(function (this: Element, sel: string) {
    return sel === ':focus-visible' ? value : real.call(this, sel)
  })
}

const mount = (n: number, extra: Partial<React.ComponentProps<typeof StageCarousel>> = {}) =>
  render(<StageCarousel images={photos(n)} thumbs={thumbs(n)} title="1 Test St" interval={6000} slide={700} {...extra} />)

beforeEach(() => {
  vi.useFakeTimers()
  stubMedia()
  for (const k of Object.keys(natural)) delete natural[k]
  Object.defineProperty(HTMLImageElement.prototype, 'naturalWidth', { configurable: true, get(this: HTMLImageElement) { return (natural[this.getAttribute('src') ?? ''] ?? [1600, 1067])[0] } })
  Object.defineProperty(HTMLImageElement.prototype, 'naturalHeight', { configurable: true, get(this: HTMLImageElement) { return (natural[this.getAttribute('src') ?? ''] ?? [1600, 1067])[1] } })
  Object.defineProperty(HTMLImageElement.prototype, 'complete', { configurable: true, get: () => false })
  HTMLDialogElement.prototype.showModal = function (this: HTMLDialogElement) { this.setAttribute('open', '') }
  HTMLDialogElement.prototype.close = function (this: HTMLDialogElement) { this.removeAttribute('open'); this.dispatchEvent(new Event('close')) }
})
afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.useRealTimers()
  Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true })
})

describe('StageCarousel layout states', () => {
  it('3+ photos: centre plus a neighbour on each side, looping round the ends', async () => {
    mount(5)
    await settle()
    expect(centre()).toBe('/p/1_l.jpg')
    expect(srcAt(-1)).toBe('/p/5_l.jpg')
    expect(srcAt(1)).toBe('/p/2_l.jpg')
    expect(offsets()).toEqual(['-2', '-1', '0', '1', '2'])
    fireEvent.click(screen.getByRole('button', { name: 'Previous photo' }))
    expect(centre()).toBe('/p/5_l.jpg')
    expect(srcAt(-1)).toBe('/p/4_l.jpg')
    expect(srcAt(1)).toBe('/p/1_l.jpg')
  })

  it('2 photos: the other photo is shown on one side only, with a single arrow and no duplicates', async () => {
    mount(2)
    await settle()
    expect(offsets()).toEqual(['0', '1'])
    expect(screen.queryByRole('button', { name: 'Previous photo' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Next photo' }))
    await settle()
    expect(centre()).toBe('/p/2_l.jpg')
    expect(offsets()).toEqual(['-1', '0'])
    expect(srcAt(-1)).toBe('/p/1_l.jpg')
    expect(screen.queryByRole('button', { name: 'Next photo' })).toBeNull()
    expect(stageImgs()).toHaveLength(2)
  })

  it('1 photo: static centred photo with no neighbours, arrows, dots or timer, but the lightbox opens', async () => {
    mount(1)
    await settle()
    expect(offsets()).toEqual(['0'])
    expect(screen.queryByRole('button', { name: /Previous photo|Next photo|Pause slideshow|Show photo/ })).toBeNull()
    expect(document.querySelector('.stage-nav')).toBeNull()
    expect(vi.getTimerCount()).toBe(0)
    fireEvent.click(screen.getByRole('button', { name: 'View photo full size' }))
    expect(document.querySelector('dialog.lightbox')).toHaveAttribute('open')
  })

  it('renders nothing for no photos', () => {
    const { container } = mount(0)
    expect(container.querySelector('.stage')).toBeNull()
  })

  it('requests the centre first, then the neighbours, then the outer ring, never the whole listing', async () => {
    mount(20)
    expect(stageImgs().map((i) => i.getAttribute('src'))).toEqual(['/p/1_l.jpg'])
    await act(async () => { loadAll() })
    expect(stageImgs().map((i) => i.getAttribute('src'))).toEqual(['/p/20_l.jpg', '/p/1_l.jpg', '/p/2_l.jpg'])
    await act(async () => { loadAll() })
    expect(stageImgs()).toHaveLength(5)
    await settle()
    expect(stageImgs()).toHaveLength(5)
  })

  it('exposes only the centre to assistive tech and names the controls', async () => {
    mount(4, { label: 'Photos of 1 Test St' })
    await settle()
    expect(region()).toHaveAccessibleName('Photos of 1 Test St')
    expect(region()).toHaveAttribute('aria-roledescription', 'carousel')
    expect(stageImgs().filter((i) => i.getAttribute('alt'))).toHaveLength(1)
    expect(centre()).toBe('/p/1_l.jpg')
    for (const name of ['Previous photo', 'Next photo', 'Pause slideshow', 'Show photo 1', 'Show photo 4', 'View photo full size']) {
      expect(screen.getByRole('button', { name })).toBeInTheDocument()
    }
    expect(screen.getByRole('button', { name: 'Show photo 1' })).toHaveAttribute('aria-current', 'true')
    expect(screen.getByRole('button', { name: 'Show photo 2' })).not.toHaveAttribute('aria-current')
    expect(document.querySelector('.stage-photos')).toHaveAttribute('aria-live', 'off')
    fireEvent.click(screen.getByRole('button', { name: 'Pause slideshow' }))
    expect(document.querySelector('.stage-photos')).toHaveAttribute('aria-live', 'polite')
  })

  it('clamps the frame to the photo natural size and shows odd shapes whole', async () => {
    natural['/p/1_l.jpg'] = [900, 600]
    natural['/p/2_l.jpg'] = [1000, 500]
    mount(3)
    await settle()
    const frame = (off: number) => slot(off)!.querySelector<HTMLElement>('.stage-frame')!
    expect(frame(0).style.maxWidth).toBe('900px')
    expect(frame(0)).toHaveAttribute('data-fit', 'cover')
    expect(frame(1).style.maxWidth).toBe('750px')
    expect(frame(1)).toHaveAttribute('data-fit', 'contain')
  })

  it('shows many photos with a window of dots around the current one', async () => {
    mount(20)
    await settle()
    const dots = screen.getAllByRole('button', { name: /^Show photo \d+$/ })
    expect(dots.length).toBeLessThan(20)
    expect(dots.filter((d) => d.getAttribute('aria-current') === 'true')).toHaveLength(1)
  })
})

describe('StageCarousel navigation', () => {
  it('clicking a side photo makes it the centre; the centre photo does not move the stage', async () => {
    mount(5)
    await settle()
    fireEvent.click(within(slot(1)!).getByRole('button'))
    expect(centre()).toBe('/p/2_l.jpg')
    fireEvent.click(within(slot(-1)!).getByRole('button'))
    expect(centre()).toBe('/p/1_l.jpg')
  })

  it('moves with the Left / Right keys and loops', async () => {
    mount(3)
    await settle()
    fireEvent.keyDown(region(), { key: 'ArrowLeft' })
    expect(centre()).toBe('/p/3_l.jpg')
    fireEvent.keyDown(region(), { key: 'ArrowRight' })
    fireEvent.keyDown(region(), { key: 'ArrowRight' })
    expect(centre()).toBe('/p/2_l.jpg')
  })

  it('dots jump to a photo by the shortest way round', async () => {
    mount(6)
    await settle()
    fireEvent.click(screen.getByRole('button', { name: 'Show photo 6' }))
    expect(centre()).toBe('/p/6_l.jpg')
    expect(srcAt(1)).toBe('/p/1_l.jpg')
  })

  it('swipes left / right but ignores short or vertical drags', async () => {
    mount(5)
    await settle()
    const el = document.querySelector<HTMLElement>('.stage-photos')!
    const touch = (from: [number, number], to: [number, number]) => {
      fireEvent.touchStart(el, { touches: [{ clientX: from[0], clientY: from[1] }] })
      fireEvent.touchEnd(el, { changedTouches: [{ clientX: to[0], clientY: to[1] }] })
    }
    touch([300, 100], [100, 110])
    expect(centre()).toBe('/p/2_l.jpg')
    touch([100, 100], [300, 100])
    expect(centre()).toBe('/p/1_l.jpg')
    touch([100, 100], [130, 100])
    touch([100, 100], [160, 400])
    expect(centre()).toBe('/p/1_l.jpg')
  })

  it('opens the lightbox with the full photo, steps through it (looping) and closes', async () => {
    mount(3)
    await settle()
    fireEvent.click(screen.getByRole('button', { name: 'View photo full size' }))
    const dlg = document.querySelector('dialog.lightbox') as HTMLDialogElement
    expect(dlg).toHaveAttribute('open')
    expect(dlg.querySelector('img')).toHaveAttribute('src', '/p/1_l.jpg')
    fireEvent.keyDown(dlg, { key: 'ArrowLeft' })
    expect(dlg.querySelector('img')).toHaveAttribute('src', '/p/3_l.jpg')
    fireEvent.click(within(dlg).getByRole('button', { name: 'Close', hidden: true }))
    expect(dlg).not.toHaveAttribute('open')
    expect(centre()).toBe('/p/3_l.jpg')
  })

  it('Enter on the centre photo opens the lightbox (it is a real button)', async () => {
    mount(3)
    await settle()
    const btn = screen.getByRole('button', { name: 'View photo full size' })
    expect(btn.tagName).toBe('BUTTON')
    fireEvent.click(btn)
    expect(document.querySelector('dialog.lightbox')).toHaveAttribute('open')
  })
})

describe('StageCarousel auto-advance', () => {
  const tick = (ms = 6000) => act(async () => { vi.advanceTimersByTime(ms) })

  it('advances every interval and loops forever', async () => {
    mount(3)
    await settle()
    for (const want of ['/p/2_l.jpg', '/p/3_l.jpg', '/p/1_l.jpg']) {
      await tick()
      await settle()
      expect(centre()).toBe(want)
    }
  })

  it('never advances onto a photo that has not loaded', async () => {
    mount(3)
    await act(async () => { fireEvent.load(stageImgs()[0]) })
    // the neighbours are requested now but have not loaded
    await tick(60000)
    expect(centre()).toBe('/p/1_l.jpg')
    await act(async () => { loadAll() })
    await tick()
    expect(centre()).toBe('/p/2_l.jpg')
  })

  it('the pause button stops it and the play button resumes it', async () => {
    mount(3)
    await settle()
    fireEvent.click(screen.getByRole('button', { name: 'Pause slideshow' }))
    await tick(60000)
    expect(centre()).toBe('/p/1_l.jpg')
    fireEvent.click(screen.getByRole('button', { name: 'Play slideshow' }))
    await tick()
    expect(centre()).toBe('/p/2_l.jpg')
  })

  it('pauses while the pointer is over the stage and resumes after', async () => {
    mount(3)
    await settle()
    fireEvent.pointerEnter(region())
    await tick(30000)
    expect(centre()).toBe('/p/1_l.jpg')
    fireEvent.pointerLeave(region())
    await tick()
    expect(centre()).toBe('/p/2_l.jpg')
  })

  it('pauses on keyboard focus and resumes on blur', async () => {
    focusVisible(true)
    mount(3)
    await settle()
    fireEvent.focusIn(screen.getByRole('button', { name: 'Next photo' }))
    await tick(30000)
    expect(centre()).toBe('/p/1_l.jpg')
    fireEvent.focusOut(region())
    await tick()
    expect(centre()).toBe('/p/2_l.jpg')
  })

  it('does not pause for pointer focus: a clicked control keeps focus but the stage keeps playing', async () => {
    focusVisible(false)
    mount(3)
    await settle()
    fireEvent.focusIn(screen.getByRole('button', { name: 'Next photo' }))
    await tick()
    expect(centre()).toBe('/p/2_l.jpg')
  })

  it('Play resumes even while a control still has keyboard focus', async () => {
    focusVisible(true)
    mount(3)
    await settle()
    const pause = screen.getByRole('button', { name: 'Pause slideshow' })
    fireEvent.focusIn(pause)
    fireEvent.click(pause)
    fireEvent.click(screen.getByRole('button', { name: 'Play slideshow' }))
    await tick()
    expect(centre()).toBe('/p/2_l.jpg')
  })

  it('pauses while the tab is hidden and while the lightbox is open', async () => {
    mount(3)
    await settle()
    Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true })
    await act(async () => { document.dispatchEvent(new Event('visibilitychange')) })
    await tick(60000)
    expect(centre()).toBe('/p/1_l.jpg')
    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true })
    await act(async () => { document.dispatchEvent(new Event('visibilitychange')) })
    fireEvent.click(screen.getByRole('button', { name: 'View photo full size' }))
    await tick(60000)
    expect(centre()).toBe('/p/1_l.jpg')
    fireEvent.click(within(document.querySelector('dialog.lightbox') as HTMLElement).getByRole('button', { name: 'Close', hidden: true }))
    await tick()
    expect(centre()).toBe('/p/2_l.jpg')
  })

  it('under prefers-reduced-motion it does not auto-advance, has no play/pause, but can be stepped by hand', async () => {
    stubMedia({ reduced: true })
    mount(3)
    await settle()
    await tick(60000)
    expect(centre()).toBe('/p/1_l.jpg')
    expect(screen.queryByRole('button', { name: /slideshow/i })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Next photo' }))
    expect(centre()).toBe('/p/2_l.jpg')
    expect(document.querySelector('.stage-photos')).toHaveAttribute('aria-live', 'polite')
  })
})

describe('StageCarousel info panel', () => {
  it('is shown on wide screens with the next four photos as small previews, and hidden otherwise', async () => {
    stubMedia({ wide: true })
    mount(8, { panel: <p>Panel text</p> })
    await settle()
    const panel = document.querySelector('.stage-panel')!
    expect(panel).toHaveTextContent('Panel text')
    const previews = Array.from(panel.querySelectorAll<HTMLImageElement>('.stage-preview img'))
    expect(previews.map((i) => i.getAttribute('src'))).toEqual(['/p/2_t.jpg', '/p/3_t.jpg', '/p/4_t.jpg', '/p/5_t.jpg'])
    fireEvent.click(within(panel as HTMLElement).getByRole('button', { name: 'Show photo 4 of 8' }))
    expect(centre()).toBe('/p/4_l.jpg')
    cleanup()
    stubMedia({ wide: false })
    mount(8, { panel: <p>Panel text</p> })
    expect(document.querySelector('.stage-panel')).toBeNull()
  })

  it.each([[210, 4], [120, 2], [50, 0]])('shows only whole preview rows: %ipx of room gives %i thumbnails', async (height, count) => {
    stubMedia({ wide: true })
    const rect = vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (this: HTMLElement) {
      const box = this.classList.contains('stage-previews-box')
      return { width: box ? 300 : 0, height: box ? height : 0, top: 0, left: 0, right: 0, bottom: 0, x: 0, y: 0, toJSON() {} } as DOMRect
    })
    vi.stubGlobal('ResizeObserver', class { observe() {} disconnect() {} unobserve() {} })
    try {
      mount(8, { panel: <p>Panel text</p> })
      await settle()
      expect(document.querySelectorAll('.stage-panel .stage-preview')).toHaveLength(count)
    } finally {
      rect.mockRestore()
      vi.unstubAllGlobals()
    }
  })
})

describe('stage colour rules (CSS)', () => {
  const css = readFileSync(resolve(process.cwd(), 'src', 'site.css'), 'utf8').replace(/\/\*[\s\S]*?\*\//g, '')
  const filterOf = (selector: string) => {
    const rule = css.split('}').find((r) => r.split('{')[0].trim() === selector)
    expect(rule, selector).toBeDefined()
    const m = /filter:\s*grayscale\(([\d.]+)\)\s*brightness\(([\d.]+)\)/.exec(rule!)
    expect(m, `${selector} filter`).not.toBeNull()
    return { gray: +m![1], bright: +m![2] }
  }
  const rest = () => filterOf('.stage-slot.is-side .stage-photo img, .stage-slot.is-far .stage-photo img')
  const hover = () => filterOf('.stage-slot.is-side .stage-photo:focus-visible img')
  const hoverMedia = () => /@media \(hover: hover\) \{ \.stage-slot\.is-side \.stage-photo:hover img \{ filter: grayscale\(([\d.]+)\) brightness\(([\d.]+)\)/.exec(css)
  const vivid = () => filterOf('.stage-photo img')

  it('side photos rest grey and dim, brighten part-way on hover / keyboard focus, and the centre is the most vivid', () => {
    expect(rest().gray).toBeGreaterThan(hover().gray)
    expect(hover().gray).toBeGreaterThan(vivid().gray)
    expect(rest().bright).toBeLessThan(hover().bright)
    expect(hover().bright).toBeLessThan(vivid().bright)
    const m = hoverMedia()
    expect(m).not.toBeNull()
    expect([+m![1], +m![2]]).toEqual([hover().gray, hover().bright])
  })

  it('never blurs anything in the stage', () => {
    const stage = css.split('\n').filter((l) => /\.stage/.test(l)).join('\n')
    expect(stage).not.toMatch(/blur\(|backdrop-filter/)
  })
})
