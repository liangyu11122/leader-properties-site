import { describe, expect, it } from 'vitest'
import { metresBetween, placesToFrame } from './nearbyFocus'

const home = { lat: -33.8786, lng: 151.1040 }
// about `m` metres due north of home
const north = (m: number, id: string) => ({ id, lat: home.lat + m / 111_195, lng: home.lng })

describe('placesToFrame', () => {
  it('measures real distances', () => {
    expect(metresBetween(home, north(1000, 'x'))).toBeGreaterThan(995)
    expect(metresBetween(home, north(1000, 'x'))).toBeLessThan(1005)
  })

  it('keeps only the places within walking range when there are plenty, so far pins do not stretch the first view', () => {
    const near = Array.from({ length: 9 }, (_, n) => north(200 + n * 150, `n${n}`))
    const far = [north(6000, 'cbd'), north(9000, 'homebush')]
    const framed = placesToFrame(home, [...far, ...near])
    expect(framed.map((p) => p.id)).toEqual(near.map((p) => p.id))
  })

  it('falls back to the nearest few so the view is never empty, even when everything is far away', () => {
    const places = Array.from({ length: 12 }, (_, n) => north(3000 + n * 500, `p${n}`))
    const framed = placesToFrame(home, places.slice().reverse())
    expect(framed.map((p) => p.id)).toEqual(['p0', 'p1', 'p2', 'p3', 'p4', 'p5', 'p6', 'p7'])
  })

  it('handles no places and fewer than the minimum', () => {
    expect(placesToFrame(home, [])).toEqual([])
    expect(placesToFrame(home, [north(5000, 'only')]).map((p) => p.id)).toEqual(['only'])
  })
})
