import { describe, expect, it } from 'vitest'
import { describeBlocks, formatDistance, formatPhone, icsDataUrl, initials, isAvailableNow, money, propertyUrl, statusLabel, telHref } from './util'
import type { PropertySummary } from './api'

describe('formatDistance', () => {
  it('rounds metres to 10 and switches to km from 1000 m; empty for unknown', () => {
    expect(formatDistance(347)).toBe('350 m')
    expect(formatDistance(999)).toBe('1000 m')
    expect(formatDistance(1250)).toBe('1.3 km')
    expect(formatDistance(null)).toBe('')
  })
})

const base = { listingType: 'sale', status: 'current', underOffer: false } as PropertySummary

describe('formatting helpers', () => {
  it('formats prices as whole Australian dollars and blanks null', () => {
    expect(money(1250000)).toBe('$1,250,000')
    expect(money(850)).toBe('$850')
    expect(money(null)).toBe('')
  })

  it('labels listings by status, under-offer and type', () => {
    expect(statusLabel(base)).toBe('For Sale')
    expect(statusLabel({ ...base, listingType: 'rent' })).toBe('For Rent')
    expect(statusLabel({ ...base, underOffer: true })).toBe('Under Offer')
    expect(statusLabel({ ...base, status: 'sold', underOffer: true })).toBe('Sold')
    expect(statusLabel({ ...base, status: 'leased' })).toBe('Leased')
  })

  it('builds dialable tel links and readable phone numbers', () => {
    expect(telHref('0412 345 678')).toBe('tel:0412345678')
    expect(formatPhone('0412345678')).toBe('0412 345 678')
    expect(formatPhone('0297461234')).toBe('02 9746 1234')
    expect(formatPhone('+61 2 9746')).toBe('+61 2 9746')
  })

  it('builds property URLs with id and slug', () => {
    expect(propertyUrl({ id: 12, slug: 'a-b' })).toBe('/property/12/a-b')
  })

  it('splits a feed description into headings, paragraphs, bullet lists and a trailing disclaimer', () => {
    const text = 'Light-filled apartment.\r\n\r\nProperty Features:\n\t• Air conditioning\n•  Built in robes\n\nPrice guide $950,000.\nDisclaimer: all info is believed correct.\nBuyers must verify.'
    expect(describeBlocks(text)).toEqual([
      { kind: 'p', text: 'Light-filled apartment.' },
      { kind: 'heading', text: 'Property Features:' },
      { kind: 'list', items: ['Air conditioning', 'Built in robes'] },
      { kind: 'p', text: 'Price guide $950,000.' },
      { kind: 'disclaimer', text: 'Disclaimer: all info is believed correct. Buyers must verify.' },
    ])
    expect(describeBlocks(null)).toEqual([])
    expect(describeBlocks(' \n\t\n')).toEqual([])
  })

  it('keeps markup in a description as plain text', () => {
    expect(describeBlocks('<img src=x onerror=alert(1)>')).toEqual([{ kind: 'p', text: '<img src=x onerror=alert(1)>' }])
  })

  it('treats an availability date of today or earlier as available now', () => {
    const now = new Date(2026, 11, 9, 15, 0)
    expect(isAvailableNow('2026-11-10T00:00:00', now)).toBe(true)
    expect(isAvailableNow('2026-12-09T00:00:00', now)).toBe(true)
    expect(isAvailableNow('2026-12-10T00:00:00', now)).toBe(false)
  })

  it('makes initials for the agent avatar', () => {
    expect(initials('Michelle Cai')).toBe('MC')
    expect(initials('alan')).toBe('A')
  })

  it('creates an ICS calendar entry for an inspection with wall-clock times', () => {
    const url = icsDataUrl('Inspection', '1 Test St, Burwood NSW', '2026-12-12T10:00:00', '2026-12-12T10:30:00')
    expect(url.startsWith('data:text/calendar')).toBe(true)
    const ics = decodeURIComponent(url.split(',')[1])
    expect(ics).toContain('DTSTART:20261212T100000')
    expect(ics).toContain('DTEND:20261212T103000')
    expect(ics).toContain('LOCATION:1 Test St, Burwood NSW')
    expect(ics).toMatch(/^BEGIN:VCALENDAR\r\n/)
  })
})
