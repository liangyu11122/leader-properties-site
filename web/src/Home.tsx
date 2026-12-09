import { useState, type FormEvent } from 'react'
import { Link, useNavigate } from 'react-router-dom'
import { api } from './api'
import { useApp } from './AppContext'
import { AgentCard, ErrorMsg, Loading, PropertyCard, SaleItem } from './Cards'
import { useAsync } from './util'

type Tab = 'buy' | 'rent' | 'sold' | 'agents'
const TABS: { key: Tab; label: string }[] = [
  { key: 'buy', label: 'Buy' }, { key: 'rent', label: 'Rent' }, { key: 'sold', label: 'Sold' }, { key: 'agents', label: 'Agents' },
]

export function Home() {
  const [q, setQ] = useState('')
  const nav = useNavigate()
  const { site } = useApp()
  const latest = useAsync(() => api.properties({ status: 'current', pageSize: 4 }), [])
  const sales = useAsync(() => api.properties({ status: 'sold', pageSize: 4 }), [])
  const suggestions = useAsync(() => (q.trim().length >= 2 ? api.suggest(q.trim()) : Promise.resolve([])), [q])
  const query = q.trim()
  const withQuery = (path: string) => (query ? `${path}?q=${encodeURIComponent(query)}` : path)

  function submit(e: FormEvent) {
    e.preventDefault()
    nav(withQuery('/buy'))
  }

  const latestItems = latest.data?.items ?? []
  const soldItems = sales.data?.items ?? []

  return (
    <>
      <section className="hero">
        <div className="hero-background" aria-hidden="true">
          <span className="hero-bg hero-bg-one" />
          <span className="hero-bg hero-bg-two" />
          <span className="hero-bg hero-bg-three" />
        </div>
        <div className="hero-search-card">
          <p>Leader property search</p>
          <nav className="hero-tabs" aria-label="Property search category">
            {TABS.map((t) => (
              <Link key={t.key} className="tab-link" to={t.key === 'agents' ? '/agents' : withQuery(`/${t.key}`)}>{t.label}</Link>
            ))}
          </nav>
          <form className="hero-search-form" onSubmit={submit}>
            <label>
              <span>Search suburb or area</span>
              <input name="q" value={q} onChange={(e) => setQ(e.target.value)} placeholder="Search suburb or area" autoComplete="off" list="suburb-suggestions" />
              <datalist id="suburb-suggestions">
                {suggestions.data?.map((s) => <option key={s.label} value={s.value}>{s.label}</option>)}
              </datalist>
            </label>
            <button className="filter-button" type="button" onClick={() => nav('/buy')}>Filters</button>
            <button className="search-button" type="submit">Search</button>
          </form>
        </div>
        <div className="hero-bottom-line">
          <span>Burwood based. Sydney focused.</span>
          <Link to="/contact">Talk to us</Link>
        </div>
      </section>

      <section className="journey-section" aria-labelledby="journey-title">
        <div className="section-heading compact">
          <p className="eyebrow">Here for your property journey</p>
          <h2 id="journey-title">Start with what you need today.</h2>
        </div>
        <div className="shortcut-grid" aria-label="Key actions">
          <Link className="shortcut-card" to="/buy"><span>01</span><strong>Buy a property</strong><small>Browse every current home for sale, with open inspection times and auctions.</small></Link>
          <Link className="shortcut-card highlight" to="/rent"><span>02</span><strong>Rent a property</strong><small>Find current rentals, book an inspection and apply online.</small></Link>
          <Link className="shortcut-card" to="/sold"><span>03</span><strong>Recently sold</strong><small>See local sold and leased results from the Leader Properties team.</small></Link>
          <Link className="shortcut-card" to="/agents"><span>04</span><strong>Find an agent</strong><small>Connect with the Leader Properties sales and management team.</small></Link>
          <Link className="shortcut-card pale" to="/contact"><span>05</span><strong>Contact us</strong><small>Ask a question, request an inspection or get in touch with the team.</small></Link>
          <Link className="shortcut-card pale" to="/suburbs"><span>06</span><strong>Suburb insights</strong><small>Explore suburb profiles built from live local listings and results.</small></Link>
        </div>
      </section>

      <section className="section-wrap">
        <div className="section-heading">
          <div><p className="eyebrow">Latest Properties</p><h2>Fresh opportunities across Sydney.</h2></div>
          <Link to="/buy">View all</Link>
        </div>
        {latest.loading && !latest.data && <Loading />}
        {latest.error && <ErrorMsg error={latest.error} onRetry={latest.retry} />}
        {latest.data && (latestItems.length ? (
          <div className={`property-grid items-${Math.min(latestItems.length, 4)}`}>{latestItems.map((p) => <PropertyCard key={p.id} p={p} />)}</div>
        ) : <p className="state-msg">No current listings yet. They appear here as soon as the CRM feed delivers them.</p>)}
      </section>

      <section className="testimonial-band">
        <div>
          <p className="eyebrow">Testimonials</p>
          <h2>Trusted by local buyers, owners and tenants.</h2>
        </div>
        <blockquote>
          <p>Professional, responsive and practical throughout the process.</p>
          <cite>Leader Properties client</cite>
        </blockquote>
      </section>

      {soldItems.length > 0 && (
        <section className="section-wrap split-section">
          <div>
            <p className="eyebrow">Recent Sales</p>
            <h2>Local results with clear presentation.</h2>
          </div>
          <div className="sales-list">
            {soldItems.map((p) => <SaleItem key={p.id} p={p} />)}
          </div>
        </section>
      )}

      <section id="agents" className="section-wrap">
        <div className="section-heading">
          <div><p className="eyebrow">Our Agents</p><h2>People first. Data supported.</h2></div>
          <Link to="/contact">Contact team</Link>
        </div>
        <div className="agent-grid">{site?.team.slice(0, 4).map((a) => <AgentCard key={a.id} a={a} />)}</div>
      </section>
    </>
  )
}
