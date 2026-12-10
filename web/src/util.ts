import { useEffect, useState } from 'react'
import type { PropertySummary } from './api'

export const money = (n: number | null | undefined) =>
  n == null ? '' : new Intl.NumberFormat('en-AU', { style: 'currency', currency: 'AUD', maximumFractionDigits: 0 }).format(n)

const timeFmt = (d: Date) => d.toLocaleTimeString('en-AU', { hour: 'numeric', minute: '2-digit' }).replace(' ', '').toLowerCase()

/** Feed times are local wall-clock strings (no zone). Parse them as-is. */
export const parseLocal = (s: string) => new Date(s)

export function formatDay(s: string) {
  return parseLocal(s).toLocaleDateString('en-AU', { weekday: 'short', day: 'numeric', month: 'short' })
}

export function formatRange(start: string, end: string) {
  return `${timeFmt(parseLocal(start))} – ${timeFmt(parseLocal(end))}`
}

export const formatLongDate = (s: string) =>
  parseLocal(s).toLocaleDateString('en-AU', { weekday: 'long', day: 'numeric', month: 'long', year: 'numeric' })

export const propertyUrl = (p: Pick<PropertySummary, 'id' | 'slug'>) => `/property/${p.id}/${p.slug}`

/** The one rule for who may apply online: current rentals only. Widening it (for example to sales) is a change here alone, plus the server check. */
export const canApply = (p: Pick<PropertySummary, 'listingType' | 'status'>) => p.listingType === 'rent' && p.status === 'current'
export const applyUrl = (id: number) => `/property/${id}/apply`

export type DescriptionBlock =
  | { kind: 'p'; text: string }
  | { kind: 'heading'; text: string }
  | { kind: 'list'; items: string[] }
  | { kind: 'disclaimer'; text: string }

const BULLET = /^\s*(?:[•●▪◦·*]|-\s)\s*/

/**
 * Turns feed description text (tabs, bullets, blank lines, trailing "Disclaimer:") into
 * renderable blocks. Output is plain text only; React escapes it, nothing is injected as HTML.
 */
export function describeBlocks(text: string | null | undefined): DescriptionBlock[] {
  const blocks: DescriptionBlock[] = []
  if (!text) return blocks
  let list: string[] | null = null
  const rest: string[] = []
  const lines = text.replace(/\r/g, '').split('\n')
  const flush = () => { if (list?.length) blocks.push({ kind: 'list', items: list }); list = null }
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i].replace(/\t/g, ' ').replace(/ {2,}/g, ' ').trim()
    if (!line) { flush(); continue }
    if (/^disclaimer\b/i.test(line)) {
      flush()
      rest.push(...lines.slice(i).map((l) => l.replace(/\s+/g, ' ').trim()).filter(Boolean))
      break
    }
    if (BULLET.test(line)) {
      const item = line.replace(BULLET, '').trim()
      if (item) (list ??= []).push(item)
      continue
    }
    flush()
    blocks.push(line.length <= 60 && line.endsWith(':') ? { kind: 'heading', text: line } : { kind: 'p', text: line })
  }
  flush()
  if (rest.length) blocks.push({ kind: 'disclaimer', text: rest.join(' ') })
  return blocks
}

/** True when an availability date (local wall-clock string) is today or earlier. */
export const isAvailableNow = (s: string, now: Date = new Date()) => {
  const d = parseLocal(s)
  const today = new Date(now.getFullYear(), now.getMonth(), now.getDate(), 23, 59, 59)
  return d.getTime() <= today.getTime()
}

export const initials = (name: string) =>
  name.split(/\s+/).filter(Boolean).slice(0, 2).map((w) => w[0].toUpperCase()).join('')

export const statusLabel = (p: PropertySummary) =>
  p.status === 'sold' ? 'Sold' : p.status === 'leased' ? 'Leased' : p.underOffer ? 'Under Offer' : p.listingType === 'rent' ? 'For Rent' : 'For Sale'

export const telHref = (phone: string) => `tel:${phone.replace(/\s+/g, '')}`

export function formatPhone(p: string) {
  const d = p.replace(/\D/g, '')
  if (d.length === 10 && d.startsWith('04')) return `${d.slice(0, 4)} ${d.slice(4, 7)} ${d.slice(7)}`
  if (d.length === 10) return `${d.slice(0, 2)} ${d.slice(2, 6)} ${d.slice(6)}`
  return p
}

export function icsDataUrl(title: string, location: string, start: string, end: string) {
  const f = (s: string) => s.replace(/[-:]/g, '').slice(0, 15)
  const ics = [
    'BEGIN:VCALENDAR', 'VERSION:2.0', 'PRODID:-//Leader Properties//EN', 'BEGIN:VEVENT',
    `UID:${f(start)}-${encodeURIComponent(location)}@leaderproperties`,
    `DTSTAMP:${new Date().toISOString().replace(/[-:]/g, '').slice(0, 15)}Z`,
    `DTSTART:${f(start)}`, `DTEND:${f(end)}`,
    `SUMMARY:${title}`, `LOCATION:${location}`, 'END:VEVENT', 'END:VCALENDAR',
  ].join('\r\n')
  return `data:text/calendar;charset=utf-8,${encodeURIComponent(ics)}`
}

export function formatDistance(m: number | null) {
  if (m == null) return ''
  return m < 1000 ? `${Math.round(m / 10) * 10} m` : `${(m / 1000).toFixed(1)} km`
}

export function useAsync<T>(fn: () => Promise<T>, deps: unknown[]) {
  const [state, setState] = useState<{ data?: T; error?: string; status?: number; loading: boolean }>({ loading: true })
  const [attempt, setAttempt] = useState(0)
  useEffect(() => {
    let live = true
    setState((s) => ({ data: s.data, loading: true }))
    fn().then(
      (data) => live && setState({ data, loading: false }),
      (e: Error & { status?: number }) => live && setState({ error: e.message, status: e.status, loading: false }),
    )
    return () => { live = false }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...deps, attempt])
  return { ...state, notFound: state.status === 404, retry: () => setAttempt((n) => n + 1) }
}
