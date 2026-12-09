import { useEffect, useRef } from 'react'
import L from 'leaflet'
import 'leaflet/dist/leaflet.css'
import type { NearbyItem } from './api'
import { FOCUS_MAX_ZOOM, FOCUS_MIN_ZOOM, placesToFrame } from './nearbyFocus'

export interface NearbyMapProps {
  lat: number
  lng: number
  tileUrl: string
  attribution: string
  items: NearbyItem[]
  selectedId: string | null
  onSelect: (id: string) => void
}

const pin = (cls: string, label: string) => L.divIcon({
  className: 'nearby-pin-wrap',
  html: `<span class="nearby-pin ${cls}" aria-hidden="true">${label}</span>`,
  iconSize: [30, 30],
  iconAnchor: [15, 15],
})

/** Leaflet map for the "What's around" block. Loaded lazily so Leaflet stays out of the main bundle. */
export default function NearbyMap({ lat, lng, tileUrl, attribution, items, selectedId, onSelect }: NearbyMapProps) {
  const host = useRef<HTMLDivElement>(null)
  const map = useRef<L.Map | null>(null)
  const layer = useRef<L.LayerGroup | null>(null)
  const markers = useRef(new Map<string, L.Marker>())
  const select = useRef(onSelect)
  const sig = items.map((i) => i.id).join('|')
  useEffect(() => { select.current = onSelect })

  useEffect(() => {
    const el = host.current
    if (!el) return
    // A one-finger drag on a phone must scroll the page, not trap it inside the map: zoom buttons and pins stay usable.
    const touch = typeof window.matchMedia === 'function' && window.matchMedia('(pointer: coarse)').matches
    const m = L.map(el, { center: [lat, lng], zoom: 15, scrollWheelZoom: false, dragging: !touch, tap: false } as L.MapOptions)
    L.tileLayer(tileUrl, { attribution, maxZoom: 19 }).addTo(m)
    L.marker([lat, lng], { icon: pin('nearby-pin-home', '&#8962;'), title: 'This property', zIndexOffset: 1000 }).addTo(m)
    layer.current = L.layerGroup().addTo(m)
    map.current = m
    const ro = typeof ResizeObserver === 'function' ? new ResizeObserver(() => m.invalidateSize()) : null
    ro?.observe(el)
    const pins = markers.current
    return () => { ro?.disconnect(); m.remove(); map.current = null; layer.current = null; pins.clear() }
  }, [lat, lng, tileUrl, attribution])

  useEffect(() => {
    const m = map.current, g = layer.current
    if (!m || !g) return
    g.clearLayers(); markers.current.clear()
    const pts: L.LatLngTuple[] = []
    const placed: { lat: number; lng: number }[] = []
    for (const i of items) {
      if (i.lat == null || i.lng == null) continue
      const mk = L.marker([i.lat, i.lng], { icon: pin(`cat-${i.category}`, ''), title: `${i.name} (${i.label})`, keyboard: true })
      mk.on('click', () => select.current(i.id))
      mk.addTo(g)
      // Leaflet only maps Enter to a click in some browsers; handle Enter and Space ourselves so pins work by keyboard everywhere
      mk.getElement()?.addEventListener('keydown', (e) => {
        if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); select.current(i.id) }
      })
      markers.current.set(i.id, mk)
      placed.push({ lat: i.lat, lng: i.lng })
    }
    // Frame the property and its walkable surroundings, mirrored around the home so the property stays at the centre; farther pins stay reachable by panning.
    const home = { lat, lng }
    for (const p of placesToFrame(home, placed)) {
      pts.push([p.lat, p.lng], [2 * lat - p.lat, 2 * lng - p.lng])
    }
    if (pts.length) {
      const zoom = Math.min(FOCUS_MAX_ZOOM, Math.max(FOCUS_MIN_ZOOM, m.getBoundsZoom(L.latLngBounds(pts), false, L.point(28, 28))))
      m.setView([lat, lng], zoom)
    } else m.setView([lat, lng], 15)
    // items is a fresh array on every parent render; only rebuild the pins when the set of places really changes
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [sig, lat, lng, tileUrl, attribution])

  useEffect(() => {
    markers.current.forEach((mk, id) => mk.getElement()?.classList.toggle('is-selected', id === selectedId))
    const mk = selectedId ? markers.current.get(selectedId) : undefined
    if (mk && map.current) map.current.panTo(mk.getLatLng())
  }, [selectedId, sig])

  return <div className="nearby-map" ref={host} role="region" aria-label="Map of places near the property" />
}
