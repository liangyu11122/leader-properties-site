import { cleanup, render, screen, waitFor } from '@testing-library/react'
import userEvent from '@testing-library/user-event'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { NearbyInfo, NearbyItem } from './api'
import { WhatsAround } from './WhatsAround'

// Leaflet needs a real layout engine; the map itself is covered by the browser tests.
vi.mock('./NearbyMap', () => ({
  default: (p: { items: NearbyItem[]; selectedId: string | null; onSelect: (id: string) => void }) => (
    <div data-testid="map" data-count={p.items.length} data-selected={p.selectedId ?? ''}>
      {p.items.map((i) => <button key={i.id} type="button" aria-label={`pin ${i.name}`} onClick={() => p.onSelect(i.id)} />)}
    </div>
  ),
}))

const json = (status: number, body?: unknown) =>
  new Response(body === undefined ? null : JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

const item = (id: string, category: string, name: string, extra: Partial<NearbyItem> = {}): NearbyItem => ({
  id, category, subcategory: category, label: category === 'transport' ? 'Train station' : 'Primary school', name, distanceM: 480, walkMinutes: 8,
  lat: -33.87, lng: 151.1, inCatchment: false, sector: null, level: null, yearRange: null, gender: null, source: 'OpenStreetMap', detail: null, ...extra,
})

const base: NearbyInfo = {
  available: true, addressHidden: false, hiddenByAgent: false, status: 'ready', lat: -33.87, lng: 151.1,
  groups: [
    { category: 'schools', label: 'School Catchment Zones', items: [item('s0', 'schools', 'Strathfield Public', { inCatchment: true, sector: 'Government', distanceM: 1250 })] },
    { category: 'transport', label: 'Transport', items: [item('p1', 'transport', 'Strathfield Station')] },
  ],
  map: { tileUrl: 'https://tiles.example/{z}/{x}/{y}.png', attribution: '&copy; OSM' },
  attributions: ['Map data: © OpenStreetMap contributors (ODbL)'], disclaimer: 'Distances are straight-line.',
}

let reply: () => Response
const fetchMock = vi.fn((_url: string) => Promise.resolve(reply()))

beforeEach(() => {
  fetchMock.mockClear(); reply = () => json(200, base); vi.stubGlobal('fetch', fetchMock)
  Element.prototype.scrollIntoView = vi.fn() // not implemented by jsdom
})
afterEach(() => { cleanup(); vi.unstubAllGlobals() })

describe('WhatsAround', () => {
  it('asks the nearby endpoint for the listing and shows the map, distances, disclaimer and attribution', async () => {
    render(<WhatsAround propertyId={12} place="1 Test St" />)
    expect(await screen.findByText('Strathfield Public')).toBeTruthy()
    expect(fetchMock.mock.calls[0][0]).toBe('/api/properties/12/nearby')
    expect(await screen.findByTestId('map')).toBeTruthy()
    expect(screen.getByText(/1\.3 km · about 8 min walk/)).toBeTruthy()
    expect(screen.getByText('In catchment')).toBeTruthy()
    expect(screen.getByText('Distances are straight-line.')).toBeTruthy()
    expect(screen.getByText(/OpenStreetMap contributors \(ODbL\)/)).toBeTruthy()
  })

  it('filters list and map by tab and supports arrow-key navigation between tabs', async () => {
    const user = userEvent.setup()
    render(<WhatsAround propertyId={1} place="x" />)
    await screen.findByText('Strathfield Public')
    expect((await screen.findByTestId('map')).dataset.count).toBe('2')

    await user.click(screen.getByRole('tab', { name: 'Transport' }))
    expect(screen.queryByText('Strathfield Public')).toBeNull()
    expect(screen.getByText('Strathfield Station')).toBeTruthy()
    expect(screen.getByTestId('map').dataset.count).toBe('1')

    screen.getByRole('tab', { name: 'Transport' }).focus()
    await user.keyboard('{Home}')
    expect(screen.getByRole('tab', { name: 'All' }).getAttribute('aria-selected')).toBe('true')
    expect(screen.getByText('Strathfield Public')).toBeTruthy()
  })

  it('selecting a pin highlights the matching card, and selecting a card name highlights the pin', async () => {
    const user = userEvent.setup()
    render(<WhatsAround propertyId={1} place="x" />)
    await user.click(await screen.findByRole('button', { name: 'pin Strathfield Station' }))
    expect(screen.getByTestId('map').dataset.selected).toBe('p1')
    expect(screen.getByRole('button', { name: 'Strathfield Station' }).getAttribute('aria-pressed')).toBe('true')
    await user.click(screen.getByRole('button', { name: 'Strathfield Public' }))
    expect(screen.getByTestId('map').dataset.selected).toBe('s0')
  })

  it('collapses long lists behind View all', async () => {
    const many = Array.from({ length: 9 }, (_, n) => item(`p${n}`, 'parks', `Park ${n}`))
    reply = () => json(200, { ...base, groups: [{ category: 'parks', label: 'Parks', items: many }] })
    const user = userEvent.setup()
    render(<WhatsAround propertyId={1} place="x" />)
    await screen.findByText('Park 0')
    expect(screen.queryByText('Park 8')).toBeNull()
    await user.click(screen.getByRole('button', { name: /View all \(9\)/ }))
    expect(screen.getByText('Park 8')).toBeTruthy()
  })

  it('hidden address: no map, no distances, says why', async () => {
    reply = () => json(200, { ...base, addressHidden: true, status: 'hidden-address', lat: null, lng: null,
      groups: [{ category: 'schools', label: 'x', items: [item('s0', 'schools', 'Zone Public', { distanceM: null, walkMinutes: null, lat: null, lng: null, inCatchment: true })] }] })
    render(<WhatsAround propertyId={1} place="Strathfield" />)
    expect(await screen.findByText('Zone Public')).toBeTruthy()
    expect(screen.queryByTestId('map')).toBeNull()
    expect(screen.queryByText(/min walk/)).toBeNull()
    expect(screen.getByText(/does not display its exact address/)).toBeTruthy()
  })

  it('hidden by the agent and no-coordinates show a message and nothing else', async () => {
    reply = () => json(200, { ...base, available: false, status: 'hidden-by-agent', hiddenByAgent: true, groups: [], lat: null, lng: null })
    const { unmount } = render(<WhatsAround propertyId={1} place="x" />)
    expect(await screen.findByText(/agent has chosen not to show/)).toBeTruthy()
    expect(screen.queryByTestId('map')).toBeNull()
    expect(screen.queryByRole('tablist')).toBeNull()
    unmount()

    reply = () => json(200, { ...base, available: false, status: 'no-coordinates', groups: [], lat: null, lng: null })
    render(<WhatsAround propertyId={1} place="x" />)
    expect(await screen.findByText(/couldn.t work out where this property is/)).toBeTruthy()
  })

  it('pending enrichment tells the visitor and "Check again" refetches', async () => {
    reply = () => json(200, { ...base, status: 'pending', groups: [] })
    const user = userEvent.setup()
    render(<WhatsAround propertyId={1} place="x" />)
    expect(await screen.findByText(/still gathering places/)).toBeTruthy()
    expect(screen.queryByText('No places found nearby.')).toBeNull()
    reply = () => json(200, base)
    await user.click(screen.getByRole('button', { name: 'Check again' }))
    expect(await screen.findByText('Strathfield Public')).toBeTruthy()
    expect(fetchMock).toHaveBeenCalledTimes(2)
  })

  it('a ready listing (e.g. sold) never shows the gathering banner, and a stuck pending one stops claiming to gather after the polling limit', async () => {
    const { unmount } = render(<WhatsAround propertyId={9} place="x" />)
    await screen.findByText('Strathfield Public')
    expect(screen.queryByText(/still gathering/)).toBeNull()
    expect(screen.queryByRole('status')).toBeNull()
    unmount()

    reply = () => json(200, { ...base, status: 'pending', groups: [] })
    vi.useFakeTimers({ shouldAdvanceTime: true })
    try {
      render(<WhatsAround propertyId={9} place="x" />)
      expect(await screen.findByText(/still gathering places/)).toBeTruthy()
      // each poll only schedules the next one after its response has rendered, so let that settle between steps
      for (let n = 0; n < 8; n++) { await vi.advanceTimersByTimeAsync(20_000); await vi.advanceTimersByTimeAsync(50) }
      expect(await screen.findByText(/will appear here once they are available/)).toBeTruthy()
      expect(screen.queryByText(/still gathering/)).toBeNull()
      const calls = fetchMock.mock.calls.length
      await vi.advanceTimersByTimeAsync(60_000)
      expect(fetchMock.mock.calls.length).toBe(calls) // stopped polling
    } finally { vi.useRealTimers() }
  })

  it('a failing API shows a friendly message and Try again recovers', async () => {
    reply = () => json(500, { error: 'boom' })
    const user = userEvent.setup()
    render(<WhatsAround propertyId={1} place="x" />)
    await waitFor(() => expect(screen.getByRole('button', { name: /try again/i })).toBeTruthy())
    expect(screen.queryByText(/Bad Gateway/i)).toBeNull()
    reply = () => json(200, base)
    await user.click(screen.getByRole('button', { name: /try again/i }))
    expect(await screen.findByText('Strathfield Public')).toBeTruthy()
  })
})
