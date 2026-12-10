import { cleanup, render, screen, within } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { MemoryRouter } from 'react-router-dom'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from './App'
import { AppProvider } from './AppContext'
import { AuthProvider } from './AuthContext'
import { canApply } from './util'

const json = (status: number, body?: unknown) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const base = {
  slug: 'x', underOffer: false, propertyType: 'Unit', fullAddress: '1 Test St, Burwood NSW 2134', images: [], imageThumbs: [],
  floorplans: [], inspections: [], agents: [], features: [], suburb: 'Burwood', state: 'NSW', postcode: '2134', suburbSlug: 'burwood', priceText: '$600 pw',
}
const listing = (id: number, listingType: string, status: string) => ({ ...base, id, externalId: `X${id}`, listingType, status })
const listings: Record<string, unknown> = {
  '/api/properties/1': listing(1, 'rent', 'current'),
  '/api/properties/2': listing(2, 'sale', 'current'),
  '/api/properties/3': listing(3, 'sale', 'sold'),
  '/api/properties/4': listing(4, 'rent', 'leased'),
}

beforeEach(() => {
  vi.stubGlobal('fetch', vi.fn((url: string) => {
    const path = String(url).split('?')[0]
    if (path === '/api/auth/me') return Promise.resolve(json(200, { isAuthenticated: false, role: 'guest', username: null, csrfToken: '' }))
    if (path === '/api/site') return Promise.resolve(json(200, { name: 'Leader Properties', contact: { address: '', phone: '', email: '' }, team: [] }))
    return Promise.resolve(listings[path] ? json(200, listings[path]) : json(404, {}))
  }))
  HTMLDialogElement.prototype.showModal ??= function (this: HTMLDialogElement) { this.setAttribute('open', '') }
})
afterEach(cleanup)

function renderAt(path: string) {
  return render(<MemoryRouter initialEntries={[path]}><AppProvider><AuthProvider><App /></AuthProvider></AppProvider></MemoryRouter>)
}

describe('who can apply online', () => {
  it('is only a current rental', () => {
    expect(canApply({ listingType: 'rent', status: 'current' })).toBe(true)
    expect(canApply({ listingType: 'rent', status: 'leased' })).toBe(false)
    expect(canApply({ listingType: 'sale', status: 'current' })).toBe(false)
    expect(canApply({ listingType: 'sale', status: 'sold' })).toBe(false)
  })

  it('a current rental offers Apply beside Email, including in the enquiry modal', async () => {
    renderAt('/property/1')
    await screen.findByRole('heading', { level: 1 })
    const quick = screen.getByRole('group', { name: 'Quick actions' })
    expect(within(quick).getByRole('link', { name: 'Apply' })).toHaveAttribute('href', '/property/1/apply')
    await userEvent.click(within(quick).getByRole('button', { name: 'Email' }))
    const link = await screen.findByRole('link', { name: 'Apply online', hidden: true })
    expect(link).toHaveAttribute('href', '/property/1/apply')
    expect(screen.getByText('Applying to rent?', { exact: false })).toBeInTheDocument()
  })

  it.each(['/property/2', '/property/3', '/property/4'])('%s has no Apply link and no Apply button in the modal', async (path) => {
    renderAt(path)
    await screen.findByRole('heading', { level: 1 })
    expect(screen.queryByRole('link', { name: /^Apply/ })).toBeNull()
    const quick = screen.getByRole('group', { name: 'Quick actions' })
    await userEvent.click(within(quick).getByRole('button', { name: 'Email' }))
    expect(screen.queryByRole('link', { name: 'Apply online', hidden: true })).toBeNull()
  })
})
