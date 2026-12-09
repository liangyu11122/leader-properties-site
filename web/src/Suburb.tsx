import { PageHero } from './PageHero'
import { Link, useParams } from 'react-router-dom'
import { api, type MixItem } from './api'
import { ErrorMsg, Loading, NotFound, PropertyCard } from './Cards'
import { money, useAsync } from './util'

function Mix({ title, items }: { title: string; items: MixItem[] }) {
  if (!items.length) return null
  return (
    <div className="mix-card">
      <h3>{title}</h3>
      {items.map((i) => (
        <div key={i.label} className="mix-row">
          <span>{i.label}</span>
          <div className="bar"><i style={{ width: `${i.percent}%` }} /></div>
          <b>{Math.round(i.percent)}%</b>
        </div>
      ))}
    </div>
  )
}

export function SuburbPage() {
  const { slug = '' } = useParams()
  const { data: s, error, loading, notFound, retry } = useAsync(() => api.suburb(slug), [slug])
  if (notFound) return <NotFound what="suburb" />
  if (error) return <div className="detail-page"><PageHero still title="Suburb" variant={2} /><ErrorMsg error={error} onRetry={retry} /><Link to="/suburbs">All suburbs</Link></div>
  if (loading && !s) return <div className="detail-page"><PageHero still title="Suburb" variant={2} /><Loading /></div>
  if (!s) return null
  const st = s.stats
  const pr = s.profile
  const d = 0.01
  const osm = s.latitude != null && s.longitude != null
    ? `https://www.openstreetmap.org/export/embed.html?bbox=${s.longitude - d},${s.latitude - d},${s.longitude + d},${s.latitude + d}&layer=mapnik`
    : null

  return (
    <>
      <PageHero eyebrow="Suburb profile" title={<>{s.suburb} {s.state} {s.postcode}</>} variant={2}>
        <p>{pr?.summary ?? `Live market snapshot for ${s.suburb}, built from Leader Properties listings and results.`}</p>
      </PageHero>
      <section className="section-wrap">
        <div className="stat-grid">
          <div className="stat"><span>For sale</span><strong>{s.forSale}</strong></div>
          <div className="stat"><span>For rent</span><strong>{s.forRent}</strong></div>
          <div className="stat"><span>Median asking price</span><strong>{st.medianSalePrice ? money(st.medianSalePrice) : '—'}</strong></div>
          <div className="stat"><span>Median weekly rent</span><strong>{st.medianWeeklyRent ? money(st.medianWeeklyRent) : '—'}</strong></div>
          <div className="stat"><span>Sold (recent)</span><strong>{st.soldCount}</strong></div>
          <div className="stat"><span>Median sold price</span><strong>{st.medianSoldPrice ? money(st.medianSoldPrice) : '—'}</strong></div>
        </div>
        <p className="muted small">Statistics are derived from this agency's own listings and are indicative only.</p>

        <div className="suburb-cols">
          <Mix title="Property types" items={st.propertyTypes} />
          <Mix title="Bedrooms" items={st.bedrooms} />
          {pr && (
            <div className="mix-card">
              <h3>Community</h3>
              <ul className="facts">
                {pr.population != null && <li><span>Population</span><b>{pr.population.toLocaleString('en-AU')}</b></li>}
                {pr.medianAge != null && <li><span>Median age</span><b>{pr.medianAge}</b></li>}
                {pr.ownerOccupiedPercent != null && <li><span>Owner occupiers</span><b>{pr.ownerOccupiedPercent}%</b></li>}
                {pr.rentersPercent != null && <li><span>Renters</span><b>{pr.rentersPercent}%</b></li>}
              </ul>
              {pr.highlights.length > 0 && <ul className="chips">{pr.highlights.map((h) => <li key={h}>{h}</li>)}</ul>}
            </div>
          )}
        </div>
        {osm && <iframe className="map-frame" title="Suburb map" src={osm} loading="lazy" />}
      </section>

      <section className="section-wrap">
        <div className="section-heading">
          <p className="eyebrow">Listings</p><h2>Properties in {s.suburb}</h2>
          <Link to={`/buy?suburb=${encodeURIComponent(s.suburb)}`}>View all</Link>
        </div>
        {s.listings.length ? <div className="property-grid">{s.listings.map((p) => <PropertyCard key={p.id} p={p} />)}</div>
          : <p className="state-msg">No listings in this suburb right now.</p>}
      </section>
    </>
  )
}

export function SuburbIndex() {
  const { data, error, loading, retry } = useAsync(() => api.suburbs(), [])
  return (
    <>
      <PageHero eyebrow="Market insights" title={<>Suburb Profiles</>} variant={2}>
        <p>Explore the suburbs where Leader Properties has listings and results.</p>
      </PageHero>
      {(error || (loading && !data)) && (
        <section className="section-wrap">
          {error && <ErrorMsg error={error} onRetry={retry} />}
          {loading && !data && <Loading />}
        </section>
      )}
      <section className="resource-grid suburb-index">
        {data?.map((s) => (
          <article key={s.slug}>
            <span>{s.forSale} for sale · {s.forRent} for rent</span>
            <h2>{s.suburb}</h2>
            <p>{s.state} {s.postcode}</p>
            <Link to={`/suburb/${s.slug}`}>View suburb profile</Link>
          </article>
        ))}
      </section>
    </>
  )
}
