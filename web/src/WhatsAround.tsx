import { lazy, Suspense, useEffect, useId, useRef, useState } from 'react'
import type { KeyboardEvent } from 'react'
import { api } from './api'
import type { NearbyItem } from './api'
import { ErrorMsg } from './Cards'
import { formatDistance, useAsync } from './util'

const NearbyMap = lazy(() => import('./NearbyMap'))

const SHORT: Record<string, string> = { schools: 'Schools', lifestyle: 'Lifestyle' }
const INITIAL = 6
const POLL_MS = 20000
const MAX_POLLS = 6

function WalkIcon() {
  return (
    <svg className="walk-icon" viewBox="0 0 24 24" width="16" height="16" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
      <circle cx="13" cy="4.5" r="1.8" />
      <path d="M9 21l2.2-6.2L9 12.5l1.8-4.2 2.7 1.7 2.5 1.3M13 14.5l2.5 2.2.8 4.3M9.7 9.6l-2 3.4" />
    </svg>
  )
}

function Card({ i, selected, onSelect, showDistance }: { i: NearbyItem; selected: boolean; onSelect: (id: string) => void; showDistance: boolean }) {
  const school = i.category === 'schools' || i.category === 'childcare'
  const tone = i.category === 'childcare' ? 'care' : i.sector === 'Private' ? 'private' : i.subcategory
  return (
    <li className={selected ? 'school-card nearby-card is-selected' : 'school-card nearby-card'} id={`nearby-${i.id}`}>
      <h3>{i.lat != null && i.lng != null
        ? <button type="button" className="nearby-name" aria-pressed={selected} onClick={() => onSelect(i.id)}>{i.name}</button>
        : i.name}</h3>
      {showDistance && i.distanceM != null && (
        <p className="school-distance"><WalkIcon /> {formatDistance(i.distanceM)}{i.walkMinutes != null ? ` · about ${i.walkMinutes} min walk` : ''}</p>
      )}
      <p className="school-tags">
        <span className={`tag tag-${tone}`}>{school && i.sector && i.category === 'schools' ? i.sector : i.label}</span>
        {i.inCatchment && <span className="tag tag-zone">In catchment</span>}
        {i.level && i.category === 'schools' && <span className="tag">{i.level}</span>}
        {i.yearRange && <span className="tag">{i.yearRange}</span>}
        {i.gender && <span className="tag">{i.gender}</span>}
        {i.detail && <span className="tag">{i.detail}</span>}
      </p>
    </li>
  )
}

/** "What's around": schools (with intake zones), childcare, transport, shopping, parks, health and lifestyle, with a map. Served by /api/properties/{id}/nearby. */
export function WhatsAround({ propertyId, place }: { propertyId: number | string; place: string }) {
  const { data, error, loading, retry } = useAsync(() => api.nearby(propertyId), [propertyId])
  const [tab, setTab] = useState('all')
  const [expanded, setExpanded] = useState(false)
  const [selected, setSelected] = useState<string | null>(null)
  const [polled, setPolled] = useState(0)
  const base = useId()
  const refs = useRef<Record<string, HTMLButtonElement | null>>({})

  // Enrichment of a freshly synced listing can still be running: look again a few times instead of leaving the block empty.
  const pending = data?.status === 'pending'
  useEffect(() => {
    if (!pending || polled >= MAX_POLLS) return
    const t = setTimeout(() => { setPolled((n) => n + 1); retry() }, POLL_MS)
    return () => clearTimeout(t)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [pending, data, polled])

  const heading = <h2 id={`${base}-h`}>What&rsquo;s around {place}</h2>
  if (error && !data) return <section className="detail-block nearby-block" aria-labelledby={`${base}-h`}>{heading}<ErrorMsg error={error} onRetry={retry} /></section>
  if (!data) return <section className="detail-block nearby-block" aria-busy={loading} aria-labelledby={`${base}-h`}>{heading}<div className="nearby-skeleton" aria-hidden="true" /></section>

  const note = (text: string) => <section className="detail-block nearby-block" aria-labelledby={`${base}-h`}>{heading}<p className="muted nearby-state">{text}</p></section>
  if (data.status === 'hidden-by-agent') return note('The agent has chosen not to show nearby places for this listing.')
  if (data.status === 'no-coordinates') return note('We couldn\u2019t work out where this property is, so nearby places aren\u2019t available yet.')

  const groups = data.groups.filter((g) => g.items.length > 0)
  const tabs = [{ key: 'all', label: 'All' }, ...groups.map((g) => ({ key: g.category, label: SHORT[g.category] ?? g.label }))]
  const active = tabs.some((t) => t.key === tab) ? tab : 'all'
  const items = active === 'all' ? groups.flatMap((g) => g.items) : (groups.find((g) => g.category === active)?.items ?? [])
  const shown = expanded ? items : items.slice(0, INITIAL)
  const showMap = !data.addressHidden && data.lat != null && data.lng != null
  const mapItems = showMap ? items.filter((i) => i.lat != null && i.lng != null) : []

  const choose = (key: string) => { setTab(key); setExpanded(false); setSelected(null) }
  const onKey = (e: KeyboardEvent<HTMLDivElement>) => {
    const i = tabs.findIndex((t) => t.key === active)
    const move = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0
    if (!move && e.key !== 'Home' && e.key !== 'End') return
    e.preventDefault()
    const n = e.key === 'Home' ? 0 : e.key === 'End' ? tabs.length - 1 : (i + move + tabs.length) % tabs.length
    choose(tabs[n].key)
    refs.current[tabs[n].key]?.focus()
  }
  const onSelect = (id: string) => {
    setSelected(id)
    const idx = items.findIndex((i) => i.id === id)
    if (idx >= INITIAL) setExpanded(true)
    requestAnimationFrame(() => document.getElementById(`nearby-${id}`)?.scrollIntoView({ block: 'nearest', behavior: 'smooth' }))
  }

  return (
    <section className="detail-block nearby-block" aria-labelledby={`${base}-h`}>
      {heading}
      {data.addressHidden && <p className="muted nearby-state">Distances and the map are not shown because this listing does not display its exact address.</p>}
      {pending && (
        <p className="nearby-state nearby-pending" role="status">
          {polled < MAX_POLLS ? 'We\u2019re still gathering places around this property.' : 'More places around this property will appear here once they are available.'}{' '}
          <button type="button" className="link-btn" onClick={retry}>Check again</button>
        </p>
      )}
      {showMap && (
        <Suspense fallback={<div className="nearby-map nearby-skeleton" aria-hidden="true" />}>
          <NearbyMap lat={data.lat!} lng={data.lng!} tileUrl={data.map.tileUrl} attribution={data.map.attribution} items={mapItems} selectedId={selected} onSelect={onSelect} />
        </Suspense>
      )}
      {tabs.length > 1 && (
        <div className="school-tabs nearby-tabs" role="tablist" aria-label="Type of place" onKeyDown={onKey}>
          {tabs.map((t) => (
            <button key={t.key} ref={(el) => { refs.current[t.key] = el }} role="tab" type="button" id={`${base}-${t.key}`}
              aria-selected={active === t.key} aria-controls={`${base}-panel`} tabIndex={active === t.key ? 0 : -1}
              onClick={() => choose(t.key)}>{t.label}</button>
          ))}
        </div>
      )}
      <div role={tabs.length > 1 ? 'tabpanel' : undefined} id={`${base}-panel`} aria-labelledby={tabs.length > 1 ? `${base}-${active}` : undefined}>
        {shown.length > 0 ? (
          <ul className="school-grid">
            {shown.map((i) => <Card key={i.id} i={i} selected={selected === i.id} onSelect={onSelect} showDistance={!data.addressHidden} />)}
          </ul>
        ) : !pending && <p className="muted nearby-state">No places found nearby.</p>}
        {items.length > INITIAL && (
          <button type="button" className="view-all" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
            {expanded ? 'Show less' : `View all (${items.length})`}
            <svg viewBox="0 0 24 24" width="16" height="16" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2.5" strokeLinecap="round" strokeLinejoin="round" className={expanded ? 'chev up' : 'chev'}><path d="M6 9l6 6 6-6" /></svg>
          </button>
        )}
      </div>
      <p className="muted school-note">{data.disclaimer}</p>
      {data.attributions.map((a) => <p key={a} className="muted school-note">{a}</p>)}
    </section>
  )
}
