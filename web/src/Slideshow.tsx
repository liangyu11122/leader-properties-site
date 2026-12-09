import { useCallback, useEffect, useRef, useState, type CSSProperties } from 'react'
import { useMedia, usePageHidden } from './useMedia'

/** Timings live here (and the matching look in site.css under "Slideshow") so they are easy to tune in one place. */
export const STOCK_SLIDES = { interval: 8000, fade: 1400, zoom: 1.05 }


interface Props {
  images: string[]
  /** time each photo stays, ms */
  interval?: number
  /** crossfade, ms */
  fade?: number
  /** the slow zoom never goes past this scale */
  zoom?: number
  /** index of the first photo */
  start?: number
  /** name for the carousel region; when set, the slideshow is announced and gets play/pause, previous/next and dots */
  label?: string
  /** alt text base for the photos of a labelled slideshow */
  alt?: string
}

/**
 * Photo slideshow that fills its positioned parent (a hero band) as a background layer.
 * Only the visible slide and the next one are loaded; it never advances until the next photo has arrived, pauses while the
 * pointer or keyboard focus is in the parent, while the tab is hidden and after the visitor pressed pause, and does not
 * auto-advance at all under prefers-reduced-motion. One photo renders as a plain static image.
 */
export function Slideshow({ images, interval = STOCK_SLIDES.interval, fade = STOCK_SLIDES.fade, zoom = STOCK_SLIDES.zoom, start = 0, label, alt = '' }: Props) {
  const n = images.length
  const [pos, setPos] = useState(() => ({ i: n ? start % n : 0, prev: -1 }))
  const [playing, setPlaying] = useState(true)
  const [pointerIn, setPointerIn] = useState(false)
  const [focusIn, setFocusIn] = useState(false)
  const [requested, setRequested] = useState<number[]>(() => [n ? start % n : 0])
  const [loaded, setLoaded] = useState<ReadonlySet<number>>(() => new Set())
  const rootRef = useRef<HTMLDivElement>(null)
  const hidden = usePageHidden()
  const reduced = useMedia('(prefers-reduced-motion: reduce)')

  const cur = n ? pos.i % n : 0
  const next = n ? (cur + 1) % n : 0
  const interactive = !!label && n > 1

  const go = useCallback((i: number) => setPos((p) => (p.i === i ? p : { i, prev: p.i })), [])
  const markLoaded = useCallback((i: number) => setLoaded((l) => (l.has(i) ? l : new Set(l).add(i))), [])

  // The parent (hero band) is the hover / focus area, so the content on top of the photos counts too.
  // Only keyboard focus pauses: a mouse click leaves the button focused, which must not hold the slideshow still.
  useEffect(() => {
    const host = rootRef.current?.parentElement
    if (!host) return
    const on = (type: string, fn: (e: Event) => void) => { host.addEventListener(type, fn); return () => host.removeEventListener(type, fn) }
    const keyboardFocus = (e: Event) => {
      try { return (e.target as Element).matches(':focus-visible') } catch { return true }
    }
    const offs = [
      on('pointerenter', () => setPointerIn(true)),
      on('pointerleave', () => setPointerIn(false)),
      on('focusin', (e) => setFocusIn(keyboardFocus(e))),
      on('focusout', () => setFocusIn(false)),
    ]
    return () => offs.forEach((off) => off())
  }, [])
  const inside = pointerIn || focusIn

  // Load the visible photo first; the next one is requested once the visible one is showing.
  useEffect(() => {
    setRequested((r) => {
      const want = [cur, ...(loaded.has(cur) ? [next] : [])]
      const merged = Array.from(new Set([...r, ...want]))
      return merged.length === r.length ? r : merged
    })
  }, [cur, next, loaded])

  const advancing = n > 1 && playing && !inside && !hidden && !reduced && loaded.has(next)
  useEffect(() => {
    if (!advancing) return
    const t = setTimeout(() => go(next), interval)
    return () => clearTimeout(t)
  }, [advancing, cur, next, interval, go])

  if (!n) return null
  const style = { '--ss-fade': `${fade}ms`, '--ss-dur': `${interval + fade}ms`, '--ss-zoom': zoom } as CSSProperties
  const regionProps = interactive
    ? { role: 'region', 'aria-roledescription': 'carousel', 'aria-label': label }
    : { 'aria-hidden': true as const }

  return (
    <div className={`ss${n < 2 ? ' ss-single' : ''}`} ref={rootRef} style={style} {...regionProps}>
      <div className="ss-stage" aria-live={interactive && !(playing && !reduced) ? 'polite' : 'off'}>
        {requested.filter((i) => i < n).map((i) => {
          const state = i === cur ? 'active' : i === pos.prev ? 'prev' : 'idle'
          const slideProps = interactive ? { role: 'group', 'aria-roledescription': 'slide', 'aria-label': `${i + 1} of ${n}`, 'aria-hidden': i !== cur } : {}
          return (
            <div key={i} className={`ss-slide is-${state}`} {...slideProps}>
              <img
                ref={(el) => { if (el?.complete && el.naturalWidth > 0) markLoaded(i) }}
                src={images[i]} alt={interactive ? `${alt}, photo ${i + 1} of ${n}` : ''}
                loading={i === (n ? start % n : 0) ? 'eager' : 'lazy'} fetchPriority={i === (n ? start % n : 0) ? 'high' : 'auto'} decoding="async"
                onLoad={() => markLoaded(i)} onError={() => markLoaded(i)}
              />
            </div>
          )
        })}
      </div>
      {interactive && (
        <div className="ss-controls">
          <button type="button" className="ss-btn" aria-label="Previous slide" onClick={() => go((cur - 1 + n) % n)}><span aria-hidden="true">‹</span></button>
          {!reduced && (
            <button type="button" className="ss-btn ss-play" aria-label={playing ? 'Pause slideshow' : 'Play slideshow'} onClick={() => { if (!playing) setFocusIn(false); setPlaying((p) => !p) }}>
              <span aria-hidden="true">{playing ? '❚❚' : '▶'}</span>
            </button>
          )}
          <button type="button" className="ss-btn" aria-label="Next slide" onClick={() => go(next)}><span aria-hidden="true">›</span></button>
          <span className="ss-dots">
            {images.map((_, i) => (
              <button key={i} type="button" className={`ss-dot${i === cur ? ' is-current' : ''}`} aria-label={`Show slide ${i + 1}`} aria-current={i === cur ? 'true' : undefined} onClick={() => go(i)}><i /></button>
            ))}
          </span>
          <span className="ss-count" aria-hidden="true">{cur + 1} / {n}</span>
        </div>
      )}
    </div>
  )
}
