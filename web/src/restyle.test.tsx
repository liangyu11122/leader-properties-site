/// <reference types="node" />
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { readFileSync } from 'node:fs'
import { resolve } from 'node:path'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'
import { AppProvider } from './AppContext'
import { AuthProvider } from './AuthContext'
import { PageHero } from './PageHero'
import { Slideshow } from './Slideshow'

const json = (status: number, body?: unknown) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const photos = (n: number, base = '/p/l') => Array.from({ length: n }, (_, i) => `${base}${i + 1}.jpg`)
const imgs = (c: HTMLElement) => Array.from(c.querySelectorAll<HTMLImageElement>('.ss-slide img'))
const loadAll = () => document.querySelectorAll('.ss-slide img').forEach((i) => fireEvent.load(i))
const active = (c: HTMLElement) => c.querySelector('.ss-slide.is-active img')?.getAttribute('src')

/** Renders the slideshow inside a hero-like parent, which is the hover / focus area. */
function show(props: Partial<React.ComponentProps<typeof Slideshow>> & { images: string[] }) {
  return render(
    <section data-testid="host"><Slideshow interval={6000} fade={1200} {...props} /><button>inside</button></section>,
  )
}

/** Loads the visible photo and the next one, which unlocks the timer. */
async function settle() {
  await act(async () => { loadAll() })
  await act(async () => { loadAll() })
}

function stubMotion(reduced: boolean) {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: reduced && query.includes('prefers-reduced-motion'), media: query, addEventListener: () => {}, removeEventListener: () => {},
    addListener: () => {}, removeListener: () => {}, onchange: null, dispatchEvent: () => false,
  }))
}

describe('Slideshow', () => {
  beforeEach(() => { vi.useFakeTimers(); stubMotion(false) })
  afterEach(() => { vi.restoreAllMocks(); vi.useRealTimers(); Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true }) })

  it('advances every interval and loops back to the first photo', async () => {
    const { container } = show({ images: photos(3), label: 'Photos' })
    await settle()
    expect(active(container)).toBe('/p/l1.jpg')
    for (const want of ['/p/l2.jpg', '/p/l3.jpg', '/p/l1.jpg']) {
      await act(async () => { vi.advanceTimersByTime(6000) })
      await settle()
      expect(active(container)).toBe(want)
    }
  })

  it('does not advance until the next photo has loaded', async () => {
    const { container } = show({ images: photos(2), label: 'Photos' })
    await act(async () => { fireEvent.load(imgs(container)[0]) })
    await act(async () => { vi.advanceTimersByTime(30000) })
    expect(active(container)).toBe('/p/l1.jpg')
    await act(async () => { loadAll() })
    await act(async () => { vi.advanceTimersByTime(6000) })
    expect(active(container)).toBe('/p/l2.jpg')
  })

  it('only requests the visible photo until it has loaded, then the next one', async () => {
    const { container } = show({ images: photos(5), label: 'Photos' })
    expect(imgs(container).map((i) => i.getAttribute('src'))).toEqual(['/p/l1.jpg'])
    expect(imgs(container)[0]).toHaveAttribute('loading', 'eager')
    await act(async () => { loadAll() })
    expect(imgs(container).map((i) => i.getAttribute('src'))).toEqual(['/p/l1.jpg', '/p/l2.jpg'])
    expect(imgs(container)[1]).toHaveAttribute('loading', 'lazy')
  })

  it('has a pause button that stops auto-advance and a play button that resumes it', async () => {
    const { container } = show({ images: photos(3), label: 'Photos' })
    await settle()
    fireEvent.click(screen.getByRole('button', { name: 'Pause slideshow' }))
    await act(async () => { vi.advanceTimersByTime(60000) })
    expect(active(container)).toBe('/p/l1.jpg')
    fireEvent.click(screen.getByRole('button', { name: 'Play slideshow' }))
    await act(async () => { vi.advanceTimersByTime(6000) })
    expect(active(container)).toBe('/p/l2.jpg')
  })

  /** jsdom has no focus-visible semantics, so the test says which kind of focus it is simulating. */
  function focusVisible(value: boolean) {
    const real = Element.prototype.matches
    vi.spyOn(Element.prototype, 'matches').mockImplementation(function (this: Element, sel: string) {
      return sel === ':focus-visible' ? value : real.call(this, sel)
    })
  }

  it('pauses while the pointer is inside the hero and resumes after', async () => {
    const { container } = show({ images: photos(3), label: 'Photos' })
    await settle()
    const host = screen.getByTestId('host')
    fireEvent.pointerEnter(host)
    await act(async () => { vi.advanceTimersByTime(30000) })
    expect(active(container)).toBe('/p/l1.jpg')
    fireEvent.pointerLeave(host)
    await act(async () => { vi.advanceTimersByTime(6000) })
    expect(active(container)).toBe('/p/l2.jpg')
  })

  it('pauses on keyboard focus and resumes on blur', async () => {
    focusVisible(true)
    const { container } = show({ images: photos(3), label: 'Photos' })
    await settle()
    const host = screen.getByTestId('host')
    fireEvent.focusIn(screen.getByRole('button', { name: 'Next slide' }))
    await act(async () => { vi.advanceTimersByTime(30000) })
    expect(active(container)).toBe('/p/l1.jpg')
    fireEvent.focusOut(host)
    await act(async () => { vi.advanceTimersByTime(6000) })
    expect(active(container)).toBe('/p/l2.jpg')
  })

  it('does not pause for pointer focus: a clicked control keeps focus but the slideshow keeps playing', async () => {
    focusVisible(false)
    const { container } = show({ images: photos(3), label: 'Photos' })
    await settle()
    fireEvent.focusIn(screen.getByRole('button', { name: 'Next slide' }))
    await act(async () => { vi.advanceTimersByTime(6000) })
    expect(active(container)).toBe('/p/l2.jpg')
  })

  it('Play resumes even while a control still has keyboard focus', async () => {
    focusVisible(true)
    const { container } = show({ images: photos(3), label: 'Photos' })
    await settle()
    const pause = screen.getByRole('button', { name: 'Pause slideshow' })
    fireEvent.focusIn(pause)
    fireEvent.click(pause)
    fireEvent.click(screen.getByRole('button', { name: 'Play slideshow' }))
    await act(async () => { vi.advanceTimersByTime(6000) })
    expect(active(container)).toBe('/p/l2.jpg')
  })

  it('pauses while the tab is hidden', async () => {
    const { container } = show({ images: photos(3), label: 'Photos' })
    await settle()
    Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true })
    await act(async () => { document.dispatchEvent(new Event('visibilitychange')) })
    await act(async () => { vi.advanceTimersByTime(60000) })
    expect(active(container)).toBe('/p/l1.jpg')
    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true })
    await act(async () => { document.dispatchEvent(new Event('visibilitychange')) })
    await act(async () => { vi.advanceTimersByTime(6000) })
    expect(active(container)).toBe('/p/l2.jpg')
  })

  it('does not auto-advance under prefers-reduced-motion, has no play/pause, but can still be stepped by hand', async () => {
    stubMotion(true)
    const { container } = show({ images: photos(3), label: 'Photos' })
    await settle()
    await act(async () => { vi.advanceTimersByTime(60000) })
    expect(active(container)).toBe('/p/l1.jpg')
    expect(screen.queryByRole('button', { name: /slideshow/i })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: 'Next slide' }))
    expect(active(container)).toBe('/p/l2.jpg')
  })

  it('one photo is static: no controls, no region, no timer', () => {
    const { container } = show({ images: photos(1), label: 'Photos' })
    expect(container.querySelector('.ss')).toHaveClass('ss-single')
    expect(screen.queryByRole('button', { name: /slide/i })).toBeNull()
    expect(screen.queryByRole('region')).toBeNull()
    expect(vi.getTimerCount()).toBe(0)
    expect(imgs(container)).toHaveLength(1)
  })

  it('renders nothing for no photos', () => {
    const { container } = show({ images: [], label: 'Photos' })
    expect(container.querySelector('.ss')).toBeNull()
  })

  it('is a labelled carousel; only the visible slide is exposed to screen readers; controls have names', async () => {
    const { container } = show({ images: photos(3), label: 'Photos of 1 Test St' })
    await settle()
    const region = screen.getByRole('region', { name: 'Photos of 1 Test St' })
    expect(region).toHaveAttribute('aria-roledescription', 'carousel')
    const slides = Array.from(region.querySelectorAll('.ss-slide'))
    expect(slides.map((s) => s.getAttribute('aria-hidden'))).toEqual(['false', 'true'])
    for (const name of ['Previous slide', 'Pause slideshow', 'Next slide', 'Show slide 1', 'Show slide 2', 'Show slide 3']) {
      expect(screen.getByRole('button', { name })).toBeInTheDocument()
    }
    fireEvent.click(screen.getByRole('button', { name: 'Show slide 3' }))
    expect(active(container)).toBe('/p/l3.jpg')
    fireEvent.click(screen.getByRole('button', { name: 'Previous slide' }))
    expect(active(container)).toBe('/p/l2.jpg')
  })

  it('an unlabelled (decorative stock) slideshow is hidden from assistive tech and has no controls', () => {
    const { container } = show({ images: photos(3) })
    expect(container.querySelector('.ss')).toHaveAttribute('aria-hidden', 'true')
    expect(screen.queryByRole('button', { name: /slide/i })).toBeNull()
  })

  it('starts on the requested photo', () => {
    const { container } = show({ images: photos(3), start: 2 })
    expect(active(container)).toBe('/p/l3.jpg')
  })
})

describe('PageHero', () => {
  beforeEach(() => stubMotion(false))

  it('shows a single given photo as a static, decorative hero', () => {
    const { container } = render(<PageHero eyebrow="x" title="Home" images={['/media/large-1.jpg']} />)
    expect(container.querySelector('.ss')).toHaveClass('ss-single')
    expect(container.querySelector('.ss')).toHaveAttribute('aria-hidden', 'true')
    expect(imgs(container).map((i) => i.getAttribute('src'))).toEqual(['/media/large-1.jpg'])
  })

  it('falls back to the three-photo stock slideshow when there are no property photos', () => {
    const { container } = render(<PageHero eyebrow="x" title="Home" />)
    expect(container.querySelector('.ss')).toBeInTheDocument()
    expect(container.querySelector('.ss')).toHaveAttribute('aria-hidden', 'true')
    expect(imgs(container)[0].getAttribute('src')).toMatch(/luxury-hero/)
  })

  it('`still` renders one static stock photo and `variant` picks a different first stock photo', () => {
    const a = render(<PageHero eyebrow="x" title="A" still variant={0} />)
    const b = render(<PageHero eyebrow="x" title="B" still variant={1} />)
    expect(a.container.querySelector('.ss')).toHaveClass('ss-single')
    expect(imgs(a.container)[0].getAttribute('src')).not.toBe(imgs(b.container)[0].getAttribute('src'))
  })
})

describe('home search tabs', () => {
  beforeEach(() => {
    stubMotion(false)
    const routes: Record<string, () => Response> = {
      '/api/auth/me': () => json(200, { isAuthenticated: false, role: 'guest', username: null, csrfToken: '' }),
      '/api/site': () => json(200, { name: 'Leader Properties', contact: { address: '', phone: '', email: '' }, team: [] }),
      '/api/properties': () => json(200, { items: [], total: 0, page: 1, pageSize: 4, totalPages: 0 }),
      '/api/properties/filters': () => json(200, { suburbs: [], propertyTypes: [] }),
      '/api/suggest': () => json(200, []),
    }
    vi.stubGlobal('fetch', vi.fn((url: string) => Promise.resolve((routes[String(url).split('?')[0]] ?? (() => json(200, [])))())))
  })

  function renderHome() {
    return render(
      <MemoryRouter initialEntries={['/']}>
        <AppProvider><AuthProvider>
          <App />
          <Routes><Route path="*" element={<Where />} /></Routes>
        </AuthProvider></AppProvider>
      </MemoryRouter>,
    )
  }
  function Where() { return null }

  const tabs = () => within(screen.getByRole('navigation', { name: 'Property search category' }))

  it('are links to /buy /rent /sold /agents, with no tab roles', async () => {
    renderHome()
    expect(tabs().queryByRole('tab')).toBeNull()
    expect(['Buy', 'Rent', 'Sold', 'Agents'].map((n) => tabs().getByRole('link', { name: n }).getAttribute('href'))).toEqual(['/buy', '/rent', '/sold', '/agents'])
  })

  it('carry the typed suburb as ?q= (not for Agents)', async () => {
    renderHome()
    await userEvent.type(screen.getByPlaceholderText('Search suburb or area'), 'Burwood 2134')
    expect(['Buy', 'Rent', 'Sold', 'Agents'].map((n) => tabs().getByRole('link', { name: n }).getAttribute('href'))).toEqual([
      '/buy?q=Burwood%202134', '/rent?q=Burwood%202134', '/sold?q=Burwood%202134', '/agents',
    ])
  })

  it('clicking Sold navigates straight away, and Search still goes to /buy', async () => {
    renderHome()
    await userEvent.click(tabs().getByRole('link', { name: 'Sold' }))
    expect(await screen.findByRole('heading', { name: /Recent Sales/i })).toBeInTheDocument()
    cleanup()
    renderHome()
    await userEvent.type(screen.getByPlaceholderText('Search suburb or area'), 'Burwood{enter}')
    expect(await screen.findByRole('heading', { name: /Buy|Properties for sale/i })).toBeInTheDocument()
  })

  it('hides the Recent sales block when nothing is sold', async () => {
    renderHome()
    await screen.findByRole('heading', { name: /Fresh opportunities/i })
    await waitFor(() => expect(screen.queryByText(/Sold results will appear here/i)).toBeNull())
    expect(screen.queryByText('Recent Sales')).toBeNull()
  })
})

const cssFile = (f: string) => readFileSync(resolve(process.cwd(), 'src', f), 'utf8')
const demoCss = cssFile('demo-styles.css')
const siteCss = cssFile('site.css')

describe('colour guard (no blue chrome)', () => {
  const files: [string, string][] = [['demo-styles.css', demoCss], ['site.css', siteCss]]
  // Semantic colours that may stay: map-pin categories, school-tag purple; the lightbox is a separate approved piece.
  const allow = /\.lightbox|\.nearby-pin\.cat-|\.tag-primary/

  function offenders() {
    const out: string[] = []
    for (const [f, css] of files) {
      css.split('\n').forEach((line: string, i: number) => {
        if (allow.test(line)) return
        for (const m of line.matchAll(/#([0-9a-f]{6}|[0-9a-f]{3})\b|rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)/gi)) {
          let r: number, g: number, b: number
          if (m[1]) {
            const h = m[1].length === 3 ? m[1].replace(/./g, (c: string) => c + c) : m[1]
            r = parseInt(h.slice(0, 2), 16); g = parseInt(h.slice(2, 4), 16); b = parseInt(h.slice(4, 6), 16)
          } else { r = +m[2]; g = +m[3]; b = +m[4] }
          if (b - r >= 20 && b >= g) out.push(`${f}:${i + 1} ${m[0]}`)
        }
      })
    }
    return out
  }

  it('has no blue-dominant hex/rgb colours outside the allowlist', () => {
    expect(offenders()).toEqual([])
  })

  it('defines the grey palette through central tokens', () => {
    for (const t of ['--ink', '--ink-2', '--accent', '--link', '--panel', '--stone', '--scrim', '--glass-solid']) expect(demoCss).toContain(`${t}:`)
  })
})
