import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter, Route, Routes } from 'react-router-dom'
import { beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'
import { AppProvider } from './AppContext'
import { AuthProvider } from './AuthContext'
import { ApplyPage } from './ApplyPage'
import { ErrorMsg } from './Cards'

const json = (status: number, body?: unknown) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const rental = {
  id: 12, slug: 'x', externalId: 'R1', listingType: 'rent', status: 'current', underOffer: false, propertyType: 'Unit',
  fullAddress: '1 Test St, Burwood NSW 2134', images: [], imageThumbs: [], floorplans: [], inspections: [], agents: [], features: [],
  suburb: 'Burwood', state: 'NSW', postcode: '2134', suburbSlug: 'burwood', priceText: '$600 pw',
}

let routes: Record<string, () => Response>
const fetchMock = vi.fn((url: string, _init?: RequestInit) => {
  const path = String(url).split('?')[0]
  const h = routes[path]
  return Promise.resolve(h ? h() : json(404, { error: 'Not found' }))
})

beforeEach(() => {
  fetchMock.mockClear()
  routes = {
    '/api/auth/me': () => json(200, { isAuthenticated: false, role: 'guest', username: null, csrfToken: '' }),
    '/api/site': () => json(200, { name: 'Leader Properties', contact: { address: '', phone: '', email: '' }, team: [] }),
    '/api/properties/12': () => json(200, rental),
    '/api/properties': () => json(200, { items: [], total: 0, page: 1, pageSize: 12, totalPages: 0 }),
    '/api/properties/filters': () => json(200, { suburbs: [], propertyTypes: [] }),
  }
  vi.stubGlobal('fetch', fetchMock)
})

function renderAt(path: string, site?: import('./api').SiteInfo) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <AppProvider site={site}><AuthProvider><App /></AuthProvider></AppProvider>
    </MemoryRouter>,
  )
}

describe('navigation', () => {
  it('has exactly Buy, Rent, Sold, Agents and Contact, with no Sell, tips or project links', async () => {
    renderAt('/contact')
    const nav = screen.getByRole('navigation', { name: 'Primary navigation' })
    const links = Array.from(nav.querySelectorAll('ul a')).map((a) => [a.textContent, a.getAttribute('href')])
    expect(links).toEqual([['Buy', '/buy'], ['Rent', '/rent'], ['Sold', '/sold'], ['Agents', '/agents'], ['Contact', '/contact']])
    expect(document.body.textContent).not.toMatch(/Buying Tips|Selling Tips|Project Listings|Market Appraisal|\bSell\b/)
  })

  it('does not render the admin bar or Admin link for guests', async () => {
    renderAt('/contact')
    await screen.findByRole('link', { name: 'Staff login' })
    expect(screen.queryByRole('link', { name: 'Admin' })).toBeNull()
    expect(screen.queryByText(/Sync now/i)).toBeNull()
  })

  it('redirects removed Sell pages to the home page', async () => {
    renderAt('/selling')
    await waitFor(() => expect(screen.getByRole('navigation', { name: 'Primary navigation' })).toBeInTheDocument())
    expect(screen.queryByText(/not found/i)).toBeNull()
  })
})

describe('not found and error states', () => {
  it('shows an in-theme not-found page with Buy / Rent / Sold links for an unknown route', () => {
    renderAt('/this/is/wrong')
    expect(screen.getByRole('heading', { name: 'Page not found' })).toBeInTheDocument()
    for (const name of ['Buy', 'Rent', 'Sold']) {
      expect(screen.getAllByRole('link', { name }).some((a) => a.closest('.not-found'))).toBe(true)
    }
    expect(document.head.querySelector('meta[name="robots"][content="noindex"]')).not.toBeNull()
  })

  it('shows property-not-found for a non-numeric id without calling the property API', async () => {
    renderAt('/property/12%EF%BC%89%E6%9C%89')
    expect(await screen.findByRole('heading', { name: 'Property not found' })).toBeInTheDocument()
    expect(fetchMock.mock.calls.some(([u]) => String(u).startsWith('/api/properties/12'))).toBe(false)
  })

  it('shows property-not-found for an unknown numeric id and never the raw status text', async () => {
    renderAt('/property/99999')
    expect(await screen.findByRole('heading', { name: 'Property not found' })).toBeInTheDocument()
    expect(document.body.textContent).not.toMatch(/Something went wrong|404 Not Found/)
  })

  it('shows a Try again button that reloads after a server error', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true })
    routes['/api/properties/12'] = () => new Response(null, { status: 500 })
    renderAt('/property/12')
    const retry = await screen.findByRole('button', { name: 'Try again' }, { timeout: 5000 })
    expect(screen.getByRole('alert')).toHaveTextContent(/couldn.t load this right now/i)
    routes['/api/properties/12'] = () => json(200, rental)
    await userEvent.setup({ advanceTimers: vi.advanceTimersByTime }).click(retry)
    expect(await screen.findByRole('heading', { level: 1, name: /1 Test St/ })).toBeInTheDocument()
  })

  it('ErrorMsg only offers Try again when a retry handler is given', async () => {
    const onRetry = vi.fn()
    const { rerender } = render(<ErrorMsg error="Nope" />)
    expect(screen.queryByRole('button')).toBeNull()
    rerender(<ErrorMsg error="Nope" onRetry={onRetry} />)
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }))
    expect(onRetry).toHaveBeenCalledOnce()
  })
})

describe('apply form file rules', () => {
  const file = (name: string, size = 10) => {
    const f = new File(['x'], name, { type: 'application/octet-stream' })
    Object.defineProperty(f, 'size', { value: size })
    return f
  }

  async function open() {
    render(
      <MemoryRouter initialEntries={['/property/12/apply']}>
        <AppProvider><AuthProvider>
          <Routes><Route path="property/:id/apply" element={<ApplyPage />} /></Routes>
        </AuthProvider></AppProvider>
      </MemoryRouter>,
    )
    await screen.findByText('Your details')
    return document.getElementById('docs') as HTMLInputElement
  }

  it('accepts PDF and photos, rejects other types and oversized files', async () => {
    const input = await open()
    const u = userEvent.setup({ applyAccept: false })
    await u.upload(input, [file('id.pdf'), file('payslip.JPG'), file('virus.exe'), file('huge.pdf', 11 * 1024 * 1024)])
    expect(screen.getByText('id.pdf')).toBeInTheDocument()
    expect(screen.getByText('payslip.JPG')).toBeInTheDocument()
    expect(screen.queryByText('virus.exe')).toBeNull()
    expect(screen.getByRole('alert')).toHaveTextContent(/larger than 10 MB|not allowed/)
  })

  it('stops at 10 files and lets a file be removed', async () => {
    const input = await open()
    const u = userEvent.setup({ applyAccept: false })
    await u.upload(input, Array.from({ length: 11 }, (_, i) => file(`doc${i}.pdf`)))
    expect(document.querySelectorAll('.file-list li')).toHaveLength(10)
    expect(screen.getByRole('alert')).toHaveTextContent(/at most 10 files/)
    await u.click(screen.getByRole('button', { name: 'Remove doc0.pdf' }))
    expect(document.querySelectorAll('.file-list li')).toHaveLength(9)
  })

  it('enforces the 15 MB total', async () => {
    const input = await open()
    const u = userEvent.setup({ applyAccept: false })
    await u.upload(input, [file('a.pdf', 9 * 1024 * 1024), file('b.pdf', 8 * 1024 * 1024)])
    expect(screen.getByText('a.pdf')).toBeInTheDocument()
    expect(screen.queryByText('b.pdf')).toBeNull()
    expect(screen.getByRole('alert')).toHaveTextContent(/15 MB/)
  })

  it('submits as multipart with consent sent as a flag and shows server field errors', async () => {
    routes['/api/properties/12/applications'] = () => json(400, { error: 'Please fix the highlighted fields.', errors: { email: 'Enter a valid email address.' } })
    const input = await open()
    const u = userEvent.setup({ applyAccept: false })
    await u.upload(input, [file('id.pdf')])
    await u.type(screen.getByLabelText(/Full name/), 'Jane Tenant')
    await u.click(screen.getByRole('button', { name: 'Submit application' }))
    expect(await screen.findByText('Enter a valid email address.')).toBeInTheDocument()
    const call = fetchMock.mock.calls.find(([url]) => String(url).endsWith('/applications'))!
    const body = (call[1] as RequestInit).body as FormData
    expect(body.get('fullName')).toBe('Jane Tenant')
    expect(body.get('privacyAccepted')).toBe('false')
    expect((body.getAll('documents')[0] as File).name).toBe('id.pdf')
  })

  it('refuses applications for non-rental listings', async () => {
    routes['/api/properties/12'] = () => json(200, { ...rental, listingType: 'sale' })
    render(
      <MemoryRouter initialEntries={['/property/12/apply']}>
        <AppProvider><AuthProvider><Routes><Route path="property/:id/apply" element={<ApplyPage />} /></Routes></AuthProvider></AppProvider>
      </MemoryRouter>,
    )
    expect(await screen.findByText(/only accepted for current rental listings/)).toBeInTheDocument()
    expect(screen.queryByRole('button', { name: 'Submit application' })).toBeNull()
  })
})

describe('property page photo carousel', () => {
  const large = [1, 2, 3, 4, 5].map((n) => `/media/${n}_l.jpg`)
  const thumbs = [1, 2, 3, 4, 5].map((n) => `/media/${n}_t.jpg`)
  const open = async (n = 5) => {
    routes['/api/properties/12'] = () => json(200, { ...rental, images: large.slice(0, n), imageThumbs: thumbs.slice(0, n) })
    renderAt('/property/12')
    return screen.findByRole('region', { name: /Photos of/ })
  }
  beforeEach(() => {
    // jsdom has no <dialog> modal support
    HTMLDialogElement.prototype.showModal = function (this: HTMLDialogElement) { this.setAttribute('open', '') }
    HTMLDialogElement.prototype.close = function (this: HTMLDialogElement) { this.removeAttribute('open'); this.dispatchEvent(new Event('close')) }
  })

  it('replaces the old hero slideshow and gallery: one carousel in the dark band, the title and address above it', async () => {
    const c = await open()
    expect(c.closest('.stage-band')).not.toBeNull()
    expect(document.querySelector('.stage-band h1')).toHaveTextContent('1 Test St')
    expect(document.querySelector('.page-hero')).toBeNull()
    expect(document.querySelector('.gallery, .thumb-bar')).toBeNull()
    // only the centre photo is requested until it has loaded
    expect(Array.from(c.querySelectorAll('.stage-photo img')).map((i) => i.getAttribute('src'))).toEqual(['/media/1_l.jpg'])
  })

  it('opens the lightbox on click with the full-size photo, navigates, and closes', async () => {
    const c = await open()
    await userEvent.click(within(c).getByRole('button', { name: 'View photo full size' }))
    const dlg = document.querySelector('dialog.lightbox') as HTMLDialogElement
    expect(dlg).toHaveAttribute('open')
    expect(document.body).toHaveClass('modal-open')
    expect(dlg.querySelector('img')).toHaveAttribute('src', '/media/1_l.jpg')
    fireEvent.keyDown(dlg, { key: 'ArrowRight' })
    expect(dlg.querySelector('img')).toHaveAttribute('src', '/media/2_l.jpg')
    expect(dlg).toHaveAccessibleName('Photo 2 of 5, full size')
    fireEvent.click(within(dlg).getByRole('button', { name: 'Close', hidden: true }))
    expect(dlg).not.toHaveAttribute('open')
    expect(document.body).not.toHaveClass('modal-open')
    expect(c.querySelector('.stage-slot.is-centre img')).toHaveAttribute('src', '/media/2_l.jpg')
  })

  it('a single-photo listing has no arrows or dots but still opens the lightbox', async () => {
    const c = await open(1)
    expect(within(c).queryByRole('button', { name: /Previous photo|Next photo|Show photo/ })).toBeNull()
    expect(c.querySelector('.stage-nav')).toBeNull()
    await userEvent.click(within(c).getByRole('button', { name: 'View photo full size' }))
    const dlg = document.querySelector('dialog.lightbox') as HTMLDialogElement
    expect(dlg.querySelector('img')).toHaveAttribute('src', '/media/1_l.jpg')
  })

  it('a listing without photos shows one stock photo with no controls', async () => {
    routes['/api/properties/12'] = () => json(200, rental)
    renderAt('/property/12')
    const c = await screen.findByRole('region', { name: /Photos of/ })
    expect(c.querySelectorAll('.stage-slot')).toHaveLength(1)
    expect(c.querySelector('.stage-slot img')).toHaveAttribute('src', '/assets/detail-croydon.jpg')
    expect(c.querySelector('.stage-nav, .stage-arrow')).toBeNull()
  })
})

describe('real feed rendering', () => {
  it('renders the description as paragraphs and a list, and shows "Available now" for a past date', async () => {
    routes['/api/properties/12'] = () => json(200, {
      ...rental, availableFrom: '2020-01-01T00:00:00', bond: null,
      description: 'Nice home.\n\nProperty Features:\n• Air conditioning\n• Ensuite\nDisclaimer: check everything.<b>x</b>',
    })
    renderAt('/property/12')
    await screen.findByText('Nice home.')
    expect(screen.getByText('Available now')).toBeInTheDocument()
    expect(screen.getByRole('heading', { name: 'Property Features:' })).toBeInTheDocument()
    expect(screen.getAllByRole('listitem').map((li) => li.textContent)).toEqual(expect.arrayContaining(['Air conditioning', 'Ensuite']))
    expect(screen.getByText(/Disclaimer: check everything\.<b>x<\/b>/)).toBeInTheDocument()
    expect(document.querySelector('.description b')).toBeNull()
    expect(screen.queryByText(/Bond/)).toBeNull()
  })

  it('shows feed agents once with initials when there is no photo, and links to their listings', async () => {
    const site = {
      name: 'Leader Properties', contact: { address: '', phone: '', email: '' },
      team: [{ id: 'a-0410768768', name: 'Michelle Cai', email: 'michelle.cai@example.com', phone: '0410 768 768', photo: null,
        listings: [{ id: 3, slug: 'burwood', fullAddress: '606A/1-17 Elsie Street, Burwood NSW 2134', listingType: 'sale', status: 'current' }] }],
    }
    routes['/api/site'] = () => json(200, site)
    renderAt('/agents')
    await screen.findByRole('heading', { name: 'Michelle Cai' })
    expect(screen.getAllByRole('heading', { name: 'Michelle Cai' })).toHaveLength(1)
    expect(screen.getByText('MC')).toBeInTheDocument()
    expect(document.querySelector('.agent-card img')).toBeNull()
    expect(screen.getByRole('link', { name: '606A/1-17 Elsie Street, Burwood NSW 2134' })).toHaveAttribute('href', '/property/3/burwood')
  })

  it('shows a thin preview notice only when the API reports a read-only preview', async () => {
    const base = { name: 'Leader Properties', contact: { address: '', phone: '', email: '' }, team: [] }
    routes['/api/site'] = () => json(200, { ...base, previewReadOnly: true })
    renderAt('/agents')
    expect(await screen.findByRole('note')).toHaveTextContent(/Preview site/)
    cleanup()
    routes['/api/site'] = () => json(200, base)
    renderAt('/agents')
    await screen.findByRole('main')
    await new Promise((r) => setTimeout(r, 30))
    expect(screen.queryByRole('note')).toBeNull()
  })
})

describe('results filters', () => {
  const lastQuery = () => {
    const calls = fetchMock.mock.calls.map(([u]) => String(u)).filter((u) => u.startsWith('/api/properties?'))
    return new URLSearchParams(calls.at(-1)!.split('?')[1])
  }

  it('/buy asks for current sale listings and /sold for sold ones, with no pre-applied filter', async () => {
    renderAt('/buy')
    await waitFor(() => expect(lastQuery().get('listingType')).toBe('sale'))
    expect(lastQuery().get('q')).toBeNull()
    cleanup()
    renderAt('/sold')
    await waitFor(() => expect(lastQuery().get('status')).toBe('sold'))
  })

  it('the filter card toggles and submitting it puts the filters into the query', async () => {
    renderAt('/rent')
    const toggle = await screen.findByRole('button', { name: /^Filters/ })
    expect(toggle).toHaveAttribute('aria-expanded', 'false')
    await userEvent.click(toggle)
    expect(screen.getByRole('button', { name: /^Hide filters/ })).toHaveAttribute('aria-expanded', 'true')
    expect(document.getElementById('filter-form')).toHaveClass('is-open')
    await userEvent.selectOptions(document.querySelector('select[name="minBeds"]')!, '3')
    await userEvent.click(within(document.getElementById('filter-form')!).getByRole('button', { name: /search|update|apply/i }))
    await waitFor(() => expect(lastQuery().get('minBeds')).toBe('3'))
    expect(lastQuery().get('listingType')).toBe('rent')
    expect(screen.getByRole('button', { name: /active\)/ })).toHaveTextContent('(1 active)')
  })
})

