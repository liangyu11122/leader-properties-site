import { Link, useParams } from 'react-router-dom'
import { api } from './api'
import { useApp } from './AppContext'
import { ErrorMsg, FeatureRow, Loading, NotFound } from './Cards'
import { PageHero } from './PageHero'
import { StageCarousel } from './StageCarousel'
import { WhatsAround } from './WhatsAround'
import { describeBlocks, formatLongDate, formatPhone, formatRange, icsDataUrl, isAvailableNow, money, statusLabel, telHref, useAsync } from './util'

export function PropertyDetailPage() {
  const { id = '' } = useParams()
  const { data: p, error, loading, notFound, retry } = useAsync(() => api.property(id), [id])
  const { openEnquiry, toggleFavourite, isFavourite } = useApp()
  if (notFound) return <NotFound what="property" />
  if (error) return <div className="detail-page"><PageHero still title="Property" /><ErrorMsg error={error} onRetry={retry} /><Link to="/buy">Back to listings</Link></div>
  if (loading && !p) return <div className="detail-page"><PageHero still title="Property" /><Loading /></div>
  if (!p) return null

  const images = p.images.length ? p.images : ['/assets/detail-croydon.jpg']
  // small variants for the panel previews; the large variant is used for the stage and the lightbox
  const thumbs = p.images.length ? (p.imageThumbs?.length === images.length ? p.imageThumbs : images) : images
  const agent = p.agents[0]
  const mapQuery = encodeURIComponent(p.fullAddress)
  const next = p.inspections[0]
  const title = p.headline || p.fullAddress
  const canApply = p.listingType === 'rent' && p.status === 'current'
  const back = p.status !== 'current' ? '/sold' : p.listingType === 'rent' ? '/rent' : '/buy'
  const callNumber = agent?.mobile || agent?.phone
  const hasInspections = p.status === 'current' && p.inspections.length > 0

  const panel = (
    <>
      <p className="eyebrow">{statusLabel(p)} · {p.propertyType}</p>
      <p className="stage-price">{p.priceText || 'Contact Agent'}</p>
      <FeatureRow p={p} />
      {next && p.status === 'current' && (
        <p className="stage-next-open"><span>Next inspection</span><a href="#inspection-times">{formatLongDate(next.start)} · {formatRange(next.start, next.end)}</a></p>
      )}
      <div className="stage-actions">
        {canApply && <Link className="btn btn-primary" to={`/property/${p.id}/apply`}>Apply for this property</Link>}
        <button className={canApply ? 'btn btn-ghost' : 'btn btn-primary'} type="button" onClick={() => openEnquiry({ kind: 'property', id: p.externalId, label: p.fullAddress })}>Enquire</button>
      </div>
    </>
  )

  return (
    <div className="detail-page">
      <section className="stage-band">
        <div className="stage-head">
          <p className="breadcrumb"><Link to={back}>← Back to results</Link> · <Link to={`/suburb/${p.suburbSlug}`}>{p.suburb} {p.state} {p.postcode}</Link></p>
          <p className="eyebrow">{statusLabel(p)} · {p.propertyType}</p>
          <h1>{title}</h1>
          <p className="stage-address">{p.fullAddress}</p>
        </div>
        <StageCarousel key={p.id} images={images} thumbs={thumbs} title={title} panel={panel} />
      </section>

      <div className="detail-layout">
        <article>
          <FeatureRow p={p} />
          {(p.landAreaSqm || p.buildingAreaSqm) && (
            <p className="areas">
              {p.landAreaSqm ? <span>Land {p.landAreaSqm} m²</span> : null}
              {p.buildingAreaSqm ? <span>Building {p.buildingAreaSqm} m²</span> : null}
            </p>
          )}
          <h2>{p.priceText || 'Contact Agent'}</h2>
          {p.listingType === 'rent' && p.bond != null && <p className="muted">Bond {money(p.bond)}</p>}
          {p.availableFrom && <p className="muted">{isAvailableNow(p.availableFrom) ? 'Available now' : `Available ${formatLongDate(p.availableFrom)}`}</p>}
          {p.status === 'sold' && p.soldDate && <p className="muted">Sold {formatLongDate(p.soldDate)}</p>}

          {describeBlocks(p.description).length > 0 && (
            <div className="description">
              {describeBlocks(p.description).map((b, i) =>
                b.kind === 'list' ? <ul key={i} className="desc-list">{b.items.map((it, k) => <li key={k}>{it}</li>)}</ul>
                  : b.kind === 'heading' ? <h3 key={i} className="desc-heading">{b.text}</h3>
                  : b.kind === 'disclaimer' ? <p key={i} className="desc-disclaimer muted">{b.text}</p>
                  : <p key={i}>{b.text}</p>)}
            </div>
          )}

          {p.status === 'current' && (
            <section className="detail-block" id="inspection-times">
              <h2>Inspection times</h2>
              {canApply && <p className="apply-cta"><Link className="btn btn-primary btn-apply" to={`/property/${p.id}/apply`}>Apply for this property</Link><span>Online application with document upload.</span></p>}
              {p.inspections.length ? (
                <ul className="inspection-list">
                  {p.inspections.map((i) => (
                    <li key={i.start}>
                      <span><strong>{formatLongDate(i.start)}</strong> {formatRange(i.start, i.end)}</span>
                      <a href={icsDataUrl(`Inspection: ${p.fullAddress}`, p.fullAddress, i.start, i.end)} download="inspection.ics">Add to calendar</a>
                    </li>
                  ))}
                </ul>
              ) : <p className="muted">No open homes scheduled. <button className="link-btn" type="button" onClick={() => openEnquiry({ kind: 'property', id: p.externalId, label: p.fullAddress })}>Ask about a private inspection</button>.</p>}
              {p.auctionDateTime && <p className="auction"><strong>Auction:</strong> {formatLongDate(p.auctionDateTime)} {formatRange(p.auctionDateTime, p.auctionDateTime).split(' – ')[0]}</p>}
            </section>
          )}

          {p.features.length > 0 && (
            <section className="detail-block">
              <h2>Features</h2>
              <ul className="chips">{p.features.map((f) => <li key={f}>{f}</li>)}</ul>
            </section>
          )}

          {p.floorplans.length > 0 && (
            <section className="detail-block">
              <h2>Floorplan</h2>
              {p.floorplans.map((f) => <img key={f} className="floorplan" src={f} alt="Floorplan" loading="lazy" />)}
            </section>
          )}

          <section className="detail-block">
            <h2>Location</h2>
            {p.streetAddress ? (
              <p>{p.fullAddress} · <a href={`https://www.google.com/maps/search/?api=1&query=${mapQuery}`} target="_blank" rel="noreferrer">Open in Google Maps ↗</a></p>
            ) : <p className="muted">Exact address is not displayed for this listing.</p>}
          </section>

          <WhatsAround propertyId={p.id} place={p.streetAddress ?? `${p.suburb} ${p.state} ${p.postcode}`} />

          <section className="suburb-card">
            <p className="eyebrow">Suburb information</p>
            <h2>{p.suburb} {p.state} {p.postcode}</h2>
            <p>Market snapshot, property mix and current listings in {p.suburb}.</p>
            <Link className="btn btn-primary" to={`/suburb/${p.suburbSlug}`}>View suburb profile</Link>
          </section>
        </article>

        <aside className="detail-agent">
          <p className="eyebrow">Contact agent</p>
          {agent ? (
            <>
              {agent.photoUrl && <img className="agent-photo" src={agent.photoUrl} alt={agent.name} />}
              <h3>{agent.name}</h3>
              {agent.phone && <p><a href={telHref(agent.phone)}>{formatPhone(agent.phone)}</a></p>}
              {agent.mobile && <p><a href={telHref(agent.mobile)}>{formatPhone(agent.mobile)}</a></p>}
            </>
          ) : <h3>Leader Properties</h3>}
          {next && p.status === 'current' && <p className="next-open">Next open: <strong>{formatLongDate(next.start)}</strong><br />{formatRange(next.start, next.end)}</p>}
          {canApply && <Link className="btn btn-primary btn-apply" to={`/property/${p.id}/apply`}>Apply for this property</Link>}
          <button className={canApply ? 'btn btn-ghost dark' : 'btn btn-primary'} type="button" onClick={() => openEnquiry({ kind: 'property', id: p.externalId, label: p.fullAddress })}>Email agent</button>
          <button className="btn btn-ghost dark" type="button" onClick={() => toggleFavourite(p.externalId)}>{isFavourite(p.externalId) ? 'Saved ✓' : 'Add favourite'}</button>
        </aside>
      </div>
      <div className="mobile-actions" role="group" aria-label="Quick actions">
        {callNumber && <a className="btn btn-ghost dark" href={telHref(callNumber)}>Call</a>}
        <button className="btn btn-ghost dark" type="button" onClick={() => openEnquiry({ kind: 'property', id: p.externalId, label: p.fullAddress })}>Email</button>
        {canApply ? <Link className="btn btn-primary" to={`/property/${p.id}/apply`}>Apply</Link>
          : hasInspections ? <a className="btn btn-primary" href="#inspection-times">Inspections</a> : null}
      </div>
    </div>
  )
}
