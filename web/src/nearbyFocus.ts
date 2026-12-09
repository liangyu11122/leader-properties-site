export interface LatLng { lat: number; lng: number }

export const FOCUS_RADIUS_M = 1800
export const FOCUS_MIN_PLACES = 8
/** The initial map view is never zoomed out further than this (about 4 km across on a phone), however far the places are. */
export const FOCUS_MIN_ZOOM = 14
export const FOCUS_MAX_ZOOM = 16

const R = 6371000
export function metresBetween(a: LatLng, b: LatLng): number {
  const rad = Math.PI / 180
  const dLat = (b.lat - a.lat) * rad, dLng = (b.lng - a.lng) * rad
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(a.lat * rad) * Math.cos(b.lat * rad) * Math.sin(dLng / 2) ** 2
  return 2 * R * Math.asin(Math.sqrt(h))
}

/**
 * The places the initial map view should show: everything within walking range of the home, but at least the nearest few so the map is never empty.
 * Farther places stay on the map (pan or zoom out to reach them); they just do not stretch the first view across the suburb.
 */
export function placesToFrame<T extends LatLng>(home: LatLng, places: T[], radiusM = FOCUS_RADIUS_M, minCount = FOCUS_MIN_PLACES): T[] {
  const byDistance = places.map((p) => ({ p, d: metresBetween(home, p) })).sort((a, b) => a.d - b.d)
  const near = byDistance.filter((x) => x.d <= radiusM)
  return (near.length >= minCount ? near : byDistance.slice(0, minCount)).map((x) => x.p)
}
