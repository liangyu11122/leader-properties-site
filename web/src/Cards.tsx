import { useEffect, useState } from 'react'
import { Link } from 'react-router-dom'
import type { PropertySummary, TeamMember } from './api'
import { useApp } from './AppContext'
import { PageHero } from './PageHero'
import { applyUrl, canApply, formatDay, formatPhone, formatRange, initials, propertyUrl, statusLabel, telHref } from './util'

export function FeatureRow({ p }: { p: Pick<PropertySummary, 'bedrooms' | 'bathrooms' | 'carSpaces'> }) {
  return (
    <ul className="feature-row" aria-label="Property features">
      {p.bedrooms != null && <li><strong>{p.bedrooms}</strong><span>bed</span></li>}
      {p.bathrooms != null && <li><strong>{p.bathrooms}</strong><span>bath</span></li>}
      {!!p.carSpaces && <li><strong>{p.carSpaces}</strong><span>car</span></li>}
    </ul>
  )
}

const FALLBACK_IMG = '/assets/property-burwood.jpg'

export function PropertyCard({ p }: { p: PropertySummary }) {
  const { openEnquiry, toggleFavourite, isFavourite } = useApp()
  const url = propertyUrl(p)
  const title = p.headline || p.fullAddress
  return (
    <article className={`property-card${p.status !== 'current' ? ' is-sold' : ''}`}>
      <Link className="property-media" to={url}>
        <img src={p.imageUrl ?? FALLBACK_IMG} alt={title} loading="lazy" />
        <span className="status-pill">{statusLabel(p)}</span>
      </Link>
      <div className="property-body">
        <h3><Link to={url}>{title}</Link></h3>
        <p className="address">{p.fullAddress}</p>
        <FeatureRow p={p} />
        <p><strong>{p.priceText || 'Contact Agent'}</strong></p>
        {p.nextInspectionStart && p.status === 'current' && (
          <p className="inspection-chip">Open {formatDay(p.nextInspectionStart)}, {formatRange(p.nextInspectionStart, p.nextInspectionEnd ?? p.nextInspectionStart)}</p>
        )}
      </div>
      <div className={`property-actions${canApply(p) ? ' has-apply' : ''}`}>
        <button type="button" onClick={() => toggleFavourite(String(p.externalId))}>{isFavourite(p.externalId) ? 'Saved' : 'Favourite'}</button>
        <button type="button" onClick={() => openEnquiry({ kind: 'property', id: p.externalId, label: p.fullAddress, applyTo: canApply(p) ? p.id : undefined })}>Email</button>
        {canApply(p) && <Link to={applyUrl(p.id)}>Apply</Link>}
      </div>
    </article>
  )
}

export function SaleItem({ p }: { p: PropertySummary }) {
  return (
    <Link to={propertyUrl(p)} className="sale-item">
      <img src={p.imageUrl ?? FALLBACK_IMG} alt={p.fullAddress} loading="lazy" />
      <div>
        <h3>{p.fullAddress}</h3>
        <p>{p.priceText || 'Sold'}</p>
      </div>
      <FeatureRow p={p} />
    </Link>
  )
}

export function AgentCard({ a }: { a: TeamMember }) {
  const { openEnquiry } = useApp()
  const listings = (a.listings ?? []).slice(0, 5)
  return (
    <article className="agent-card">
      {a.photo ? <img src={a.photo} alt={a.name} loading="lazy" /> : <div className="agent-avatar" aria-hidden="true">{initials(a.name)}</div>}
      <h3>{a.name}</h3>
      {a.email && <p>{a.email}</p>}
      {a.phone && <a href={telHref(a.phone)}>{formatPhone(a.phone)}</a>}
      {listings.length > 0 && (
        <ul className="agent-listings" aria-label={`${a.name}'s listings`}>
          {listings.map((l) => <li key={l.id}><Link to={propertyUrl(l)}>{l.fullAddress}</Link></li>)}
        </ul>
      )}
      <button className="agent-email" type="button" onClick={() => openEnquiry({ kind: 'agent', id: a.id, label: a.name })}>Email agent</button>
    </article>
  )
}

export function Loading({ what = 'Loading…' }: { what?: string }) {
  const [slow, setSlow] = useState(false)
  useEffect(() => { const t = setTimeout(() => setSlow(true), 3000); return () => clearTimeout(t) }, [])
  return <p className="state-msg" role="status">{slow ? 'Still trying to reach the server… retrying.' : what}</p>
}

export function ErrorMsg({ error, onRetry }: { error: string; onRetry?: () => void }) {
  return (
    <div className="state-msg error" role="alert">
      <p>{error}</p>
      {onRetry && <button type="button" className="btn btn-primary" onClick={onRetry}>Try again</button>}
    </div>
  )
}

/** In-theme "not found" page for unknown or malformed ids and unmatched URLs. */
export function NotFound({ what = 'page' }: { what?: string }) {
  useEffect(() => {
    const m = document.createElement('meta')
    m.name = 'robots'; m.content = 'noindex'
    document.head.appendChild(m)
    return () => { m.remove() }
  }, [])
  return (
    <div className="detail-page not-found">
      <PageHero still eyebrow="404" title={`${what[0].toUpperCase()}${what.slice(1)} not found`} />
      <section className="state-msg">
        <p>We couldn&rsquo;t find the {what} you were looking for. It may have been sold, leased or removed, or the link may be incomplete.</p>
        <p className="not-found-links">
          <Link className="btn btn-primary" to="/buy">Buy</Link>
          <Link className="btn btn-ghost" to="/rent">Rent</Link>
          <Link className="btn btn-ghost" to="/sold">Sold</Link>
          <Link className="btn btn-ghost" to="/">Home</Link>
        </p>
      </section>
    </div>
  )
}
