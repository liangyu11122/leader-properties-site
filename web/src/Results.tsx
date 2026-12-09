import { useEffect, useState, type FormEvent } from 'react'
import { Link, useSearchParams } from 'react-router-dom'
import { api } from './api'
import { ErrorMsg, Loading, PropertyCard } from './Cards'
import { PageHero } from './PageHero'
import { useAsync } from './util'

export type Mode = 'buy' | 'rent' | 'sold'

const SALE_PRICES = [300000, 500000, 700000, 900000, 1000000, 1500000, 2000000, 3000000]
const RENT_PRICES = [300, 400, 500, 600, 800, 1000, 1500]
const fmt = (n: number) => '$' + n.toLocaleString('en-AU')

const COPY: Record<Mode, { eyebrow: string; title: string; text: string }> = {
  buy: { eyebrow: 'Buying', title: 'Properties for Sale', text: 'Every current sale listing from the live property feed.' },
  rent: { eyebrow: 'Renting', title: 'Properties for Lease', text: 'Every current rental listing, with inspection times and online applications.' },
  sold: { eyebrow: 'Sold', title: 'Recent Sales & Leased', text: 'Recently sold and leased properties across our local suburbs.' },
}

export function Results({ mode }: { mode: Mode }) {
  const [sp, setSp] = useSearchParams()
  const filters = useAsync(() => api.filters(), [])
  const copy = COPY[mode]
  const prices = mode === 'rent' ? RENT_PRICES : SALE_PRICES

  const get = (k: string) => sp.get(k) ?? ''
  const page = Number(get('page')) || 1
  const [q, setQ] = useState(get('q'))
  useEffect(() => setQ(get('q')), [sp.get('q')]) // eslint-disable-line react-hooks/exhaustive-deps

  const apiParams = {
    q: get('q'), listingType: mode === 'rent' ? 'rent' : mode === 'buy' ? 'sale' : undefined,
    status: mode === 'sold' ? 'sold' : 'current',
    suburb: get('suburb'), propertyType: get('propertyType'),
    minPrice: get('minPrice'), maxPrice: get('maxPrice'),
    minBeds: get('minBeds'), minBaths: get('minBaths'), minCars: get('minCars'),
    openHomes: get('openHomes'), auction: get('auction'),
    sort: get('sort'), page, pageSize: 12,
  }
  const result = useAsync(() => api.properties(apiParams), [mode, sp.toString()])

  function update(changes: Record<string, string>) {
    const next = new URLSearchParams(sp)
    for (const [k, v] of Object.entries(changes)) v ? next.set(k, v) : next.delete(k)
    if (!('page' in changes)) next.delete('page')
    setSp(next)
  }

  function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const f = new FormData(e.currentTarget)
    const val = (k: string) => (f.get(k) as string) || ''
    update({
      q: q.trim(), suburb: val('suburb'), propertyType: val('propertyType'), minPrice: val('minPrice'), maxPrice: val('maxPrice'),
      minBeds: val('minBeds'), minBaths: val('minBaths'), minCars: val('minCars'),
    })
  }

  const active = ['q', 'suburb', 'propertyType', 'minPrice', 'maxPrice', 'minBeds', 'minBaths', 'minCars', 'openHomes', 'auction'].some((k) => get(k))
  const activeCount = ['q', 'suburb', 'propertyType', 'minPrice', 'maxPrice', 'minBeds', 'minBaths', 'minCars', 'openHomes', 'auction'].filter((k) => get(k)).length
  const [showFilters, setShowFilters] = useState(false)
  const data = result.data

  return (
    <section className="listing-page">
      <PageHero eyebrow={copy.eyebrow} title={copy.title} variant={mode === 'buy' ? 0 : mode === 'rent' ? 1 : 2}>
        <p>{copy.text}</p>
      </PageHero>
      <div className="filter-card-wrap">
        <div className="hero-search-card filter-card">
          <nav className="hero-tabs" aria-label="Browse properties">
            {(['buy', 'rent', 'sold', 'agents'] as const).map((k) => (
              <Link key={k} to={`/${k}`} className={k === mode ? 'is-active' : undefined} aria-current={k === mode ? 'page' : undefined}>
                {k === 'buy' ? 'Buy' : k === 'rent' ? 'Rent' : k === 'sold' ? 'Sold' : 'Agents'}
              </Link>
            ))}
          </nav>
          <button type="button" className="filter-toggle" aria-expanded={showFilters} aria-controls="filter-form" onClick={() => setShowFilters((s) => !s)}>
            {showFilters ? 'Hide filters' : 'Filters'}{activeCount > 0 ? ` (${activeCount} active)` : ''}
          </button>
          <form id="filter-form" className={`filter-form${showFilters ? ' is-open' : ''}`} onSubmit={submit} key={sp.toString()}>
            <label className="wide-field"><span>Keyword or postcode</span><input value={q} onChange={(e) => setQ(e.target.value)} placeholder="e.g. Burwood, 2135" /></label>
            <label><span>Suburb</span>
              <select name="suburb" defaultValue={get('suburb')}>
                <option value="">Any</option>
                {filters.data?.suburbs.map((s) => <option key={s.suburb + s.postcode} value={s.suburb}>{s.suburb}</option>)}
              </select>
            </label>
            <label><span>Type</span>
              <select name="propertyType" defaultValue={get('propertyType')}>
                <option value="">Any</option>
                {filters.data?.propertyTypes.map((t) => <option key={t}>{t}</option>)}
              </select>
            </label>
            <label><span>Min price</span>
              <select name="minPrice" defaultValue={get('minPrice')}>
                <option value="">Any</option>
                {prices.map((n) => <option key={n} value={n}>{fmt(n)}</option>)}
              </select>
            </label>
            <label><span>Max price</span>
              <select name="maxPrice" defaultValue={get('maxPrice')}>
                <option value="">Any</option>
                {prices.map((n) => <option key={n} value={n}>{fmt(n)}</option>)}
              </select>
            </label>
            <label><span>Bedrooms</span>
              <select name="minBeds" defaultValue={get('minBeds')}>
                <option value="">Any</option>
                {[1, 2, 3, 4, 5].map((n) => <option key={n} value={n}>{n}+</option>)}
              </select>
            </label>
            <label><span>Bathrooms</span>
              <select name="minBaths" defaultValue={get('minBaths')}>
                <option value="">Any</option>
                {[1, 2, 3, 4].map((n) => <option key={n} value={n}>{n}+</option>)}
              </select>
            </label>
            <label><span>Parking</span>
              <select name="minCars" defaultValue={get('minCars')}>
                <option value="">Any</option>
                {[1, 2, 3].map((n) => <option key={n} value={n}>{n}+</option>)}
              </select>
            </label>
            {mode !== 'sold' && (
              <label className="check"><input type="checkbox" checked={get('openHomes') === 'true'} onChange={(e) => update({ openHomes: e.target.checked ? 'true' : '' })} /> <em>Open homes only</em></label>
            )}
            <div className="filter-actions">
              <button className="search-button" type="submit">Search</button>
              {active && <button className="filter-button" type="button" onClick={() => setSp(new URLSearchParams())}>Clear</button>}
            </div>
          </form>
        </div>
      </div>
      <section className="results-shell single">
        <div>
          <div className="results-toolbar">
            <span>{data ? `${data.total} ${data.total === 1 ? 'property' : 'properties'} found` : 'Searching…'}</span>
            <select aria-label="Sort listings" value={get('sort')} onChange={(e) => update({ sort: e.target.value })}>
              <option value="">Newest first</option>
              <option value="priceAsc">Price low to high</option>
              <option value="priceDesc">Price high to low</option>
            </select>
          </div>
          {result.error && <ErrorMsg error={result.error} onRetry={result.retry} />}
          {result.loading && !data && <Loading />}
          {data && data.items.length > 0 && <div className="property-grid wide">{data.items.map((p) => <PropertyCard key={p.id} p={p} />)}</div>}
          {data && data.items.length === 0 && (
            <div className="empty-state">
              <p className="eyebrow">{copy.eyebrow}</p>
              {active ? (
                <>
                  <h2>No properties match your search.</h2>
                  <p>Try widening your filters, or contact the Leader Properties team about upcoming listings, inspections and applications.</p>
                  <div className="empty-actions">
                    <button type="button" className="btn btn-primary" onClick={() => setSp(new URLSearchParams())}>Clear filters</button>
                    <Link className="btn btn-ghost" to="/contact">Enquire now</Link>
                  </div>
                </>
              ) : mode === 'sold' ? (
                <>
                  <h2>No sold results yet.</h2>
                  <p>Sold and leased results will appear here as the team completes sales. In the meantime, browse what is currently available.</p>
                  <div className="empty-actions">
                    <Link className="btn btn-primary" to="/buy">Browse for sale</Link>
                    <Link className="btn btn-ghost" to="/rent">Browse for rent</Link>
                  </div>
                </>
              ) : (
                <>
                  <h2>{mode === 'rent' ? 'No rentals available right now.' : 'No properties for sale right now.'}</h2>
                  <p>New listings appear here as soon as they are published. Contact the Leader Properties team to hear about upcoming properties first.</p>
                  <div className="empty-actions">
                    <Link className="btn btn-primary" to="/contact">Enquire now</Link>
                    <Link className="btn btn-ghost" to={mode === 'rent' ? '/buy' : '/rent'}>{mode === 'rent' ? 'Browse for sale' : 'Browse for rent'}</Link>
                  </div>
                </>
              )}
            </div>
          )}
          {data && data.totalPages > 1 && (
            <nav className="pagination" aria-label="Pagination">
              <button type="button" className="btn btn-ghost" disabled={page <= 1} onClick={() => update({ page: String(page - 1) })}>← Previous</button>
              <span>Page {data.page} of {data.totalPages}</span>
              <button type="button" className="btn btn-ghost" disabled={page >= data.totalPages} onClick={() => update({ page: String(page + 1) })}>Next →</button>
            </nav>
          )}
        </div>
      </section>
    </section>
  )
}
