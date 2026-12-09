import { expect, test } from './helpers'

// Shapes taken from the real Reapit/Agentbox feed (sanitised). Everything is stubbed with page.route, so the pass/skip
// counts do not depend on what happens to be in the throw-away API or on any git-ignored local data.
const BURWOOD = {
  id: 903, slug: '606a-1-17-elsie-street-burwood-nsw-2134', externalId: '1P10966', listingType: 'sale', status: 'current', underOffer: false,
  propertyType: 'Apartment', streetAddress: '606A/1-17 Elsie Street', suburb: 'Burwood', state: 'NSW', postcode: '2134', suburbSlug: 'burwood-nsw-2134',
  fullAddress: '606A/1-17 Elsie Street, Burwood NSW 2134', priceText: '$950,000 - $980,000', price: 950000, bedrooms: 2, bathrooms: 2, carSpaces: 1,
  landAreaSqm: null, headline: 'Modern two bedroom apartment', imageUrl: 'https://images.sales.reapit.com.au/2318/burwood-m.jpg', isNew: true,
  nextInspectionStart: '2026-12-09T15:00:00', nextInspectionEnd: '2026-12-09T15:30:00', auctionDateTime: null, availableFrom: null,
}
const BURWOOD_DETAIL = {
  ...BURWOOD,
  description: 'Bright apartment close to the station.\n\nProperty Features:\n\t• Air conditioning\n\t• Built in robes\n\nQuarterly Outgoings (approx.):\n• Council: $350\n\nDisclaimer: buyers should rely on their own enquiries.',
  features: ['Air conditioning', 'Ensuite', 'Close to Schools', 'Security System'],
  images: ['https://images.sales.reapit.com.au/2318/burwood-m.jpg', 'https://images.sales.reapit.com.au/2318/burwood-a.jpg'],
  imageThumbs: [], floorplans: ['https://images.sales.reapit.com.au/2318/burwood-floor.jpg'],
  inspections: [{ start: '2026-12-09T15:00:00', end: '2026-12-09T15:30:00' }, { start: '2026-12-12T11:00:00', end: '2026-12-12T11:30:00' }],
  agents: [
    { name: 'Michelle Cai', phone: '02 9745 5038', mobile: '0410 768 768', email: 'michelle.cai@example.com', photoUrl: null },
    { name: 'Haixia Qiao', phone: '02 9745 5038', mobile: '0403 695 360', email: 'haixia.qiao@example.com', photoUrl: null },
  ],
  latitude: -33.8786, longitude: 151.1031, bond: null, buildingAreaSqm: null, soldPrice: null, soldDate: null,
}
const AUSTRAL = { ...BURWOOD, id: 901, slug: '17-lippizan-road-austral-nsw-2179', externalId: '1P10983', listingType: 'rent', propertyType: 'House',
  streetAddress: '17 Lippizan Road', suburb: 'Austral', postcode: '2179', suburbSlug: 'austral-nsw-2179', fullAddress: '17 Lippizan Road, Austral NSW 2179',
  priceText: '$780 pw', price: 780, bedrooms: 4, headline: 'Family home', nextInspectionStart: null, nextInspectionEnd: null }
const STRATHFIELD = { ...BURWOOD, id: 902, slug: '203-39-cooper-street-strathfield-nsw-2135', externalId: '1P10948', streetAddress: '203/39 Cooper Street',
  suburb: 'Strathfield', postcode: '2135', suburbSlug: 'strathfield-nsw-2135', fullAddress: '203/39 Cooper Street, Strathfield NSW 2135',
  priceText: '$600,000 - $650,000', price: 600000, headline: 'Strathfield apartment', nextInspectionStart: null, nextInspectionEnd: null }

const TEAM = [
  { id: 'a-1', name: 'John Zhou', email: 'john.zhou@example.com', phone: '0400 000 001', photo: null, listings: [{ id: 901, slug: AUSTRAL.slug, fullAddress: AUSTRAL.fullAddress, listingType: 'rent', status: 'current' }] },
  { id: 'a-2', name: 'Alan Lin', email: 'alan.lin@example.com', phone: '0400 000 002', photo: null, listings: [{ id: 902, slug: STRATHFIELD.slug, fullAddress: STRATHFIELD.fullAddress, listingType: 'sale', status: 'current' }] },
  { id: 'a-3', name: 'Michelle Cai', email: 'michelle.cai@example.com', phone: '0400 000 003', photo: null, listings: [{ id: 903, slug: BURWOOD.slug, fullAddress: BURWOOD.fullAddress, listingType: 'sale', status: 'current' }] },
  { id: 'a-4', name: 'Haixia Qiao', email: 'haixia.qiao@example.com', phone: '0400 000 004', photo: null, listings: [{ id: 903, slug: BURWOOD.slug, fullAddress: BURWOOD.fullAddress, listingType: 'sale', status: 'current' }] },
]

test.describe('real feed shapes', () => {
  test.beforeEach(async ({ page }) => {
    await page.route('**/api/site', (r) => r.fulfill({ json: { name: 'Leader Properties', contact: { address: '', phone: '', email: '' }, team: TEAM } }))
    await page.route('**/api/properties/903', (r) => r.fulfill({ json: BURWOOD_DETAIL }))
    await page.route('**/api/properties/903/nearby', (r) => r.fulfill({ json: { available: true, addressHidden: true, hiddenByAgent: false, status: 'hidden-address',
      lat: null, lng: null, groups: [], map: null, attributions: [], disclaimer: '' } }))
    await page.route((u) => u.pathname === '/api/properties', (r) => r.fulfill({ json: { items: [BURWOOD], total: 1, page: 1, pageSize: 12, totalPages: 1 } }))
  })

  test('the Burwood card shows the feed address and price range, and opens its detail page', async ({ page }) => {
    await page.goto('/buy')
    const card = page.locator('.property-card', { hasText: '606A/1-17 Elsie Street' })
    await expect(card).toBeVisible()
    await expect(card).toContainText('$950,000 - $980,000')
    await expect(card).toContainText('3:00pm')
    await card.getByRole('link', { name: 'Modern two bedroom apartment', exact: true }).click()
    await expect(page).toHaveURL(/\/property\/903\//)
    await expect(page.getByRole('heading', { level: 1 })).toContainText('Modern two bedroom apartment')
  })

  test('the Burwood detail page shows Sydney-time inspections, a formatted description, features, floorplan and no bond', async ({ page }) => {
    await page.goto('/property/903/' + BURWOOD.slug)
    const times = page.locator('#inspection-times .inspection-list li')
    await expect(times).toHaveCount(2)
    await expect(times.first()).toContainText(/Wednesday 9 December 2026/)
    await expect(times.first()).toContainText('3:00pm – 3:30pm')
    await expect(times.nth(1)).toContainText(/Saturday 12 December 2026/)
    await expect(times.nth(1)).toContainText('11:00am – 11:30am')

    const desc = page.locator('.description')
    await expect(desc.locator('ul li')).toHaveCount(3)
    await expect(desc.getByRole('heading', { name: 'Property Features:' })).toBeVisible()
    await expect(desc.locator('.desc-disclaimer')).toContainText('Disclaimer:')
    await expect(page.locator('.chips li')).toContainText(['Air conditioning', 'Ensuite', 'Close to Schools', 'Security System'])
    await expect(page.locator('img.floorplan')).toHaveCount(1)
    await expect(page.getByText('Bond')).toHaveCount(0)
    await expect(page.getByRole('heading', { name: '$950,000 - $980,000' })).toBeVisible()
  })

  test('the Agents page shows each of the four distinct agents once, with initials and their listings', async ({ page }) => {
    await page.goto('/agents')
    for (const name of ['John Zhou', 'Alan Lin', 'Michelle Cai', 'Haixia Qiao']) {
      await expect(page.locator('.agent-card h3', { hasText: name })).toHaveCount(1)
    }
    await expect(page.locator('.agent-card')).toHaveCount(4)
    await expect(page.locator('.agent-avatar').first()).toHaveText('JZ')
    await expect(page.locator('.agent-card', { hasText: 'Michelle Cai' }).getByRole('link', { name: BURWOOD.fullAddress })).toHaveAttribute('href', `/property/903/${BURWOOD.slug}`)
    const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)
    expect(overflow).toBeLessThanOrEqual(1)
  })
})
