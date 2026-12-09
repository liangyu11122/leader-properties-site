import { useCallback, useEffect, useLayoutEffect, useRef, useState, type CSSProperties, type ReactNode } from 'react'
import { arrowKeys, Lightbox, useSwipe } from './Lightbox'
import { useMedia, usePageHidden } from './useMedia'

/** Timings live here (and the matching look in site.css under "Stage carousel") so they are easy to tune in one place. */
export const STAGE = { interval: 5800, slide: 700 }

const MAX_WIDTH = 1180
const DOT_WINDOW = 12
const PREVIEW_GAP = 8 // px, same as .stage-previews in site.css
const mod = (a: number, n: number) => ((a % n) + n) % n

type Dim = { w: number; h: number }
type Slot = { key: string; i: number; off: number }

interface Props {
  images: string[]
  /** small variants for the preview grid in the side panel (same length as images) */
  thumbs?: string[]
  title: string
  label?: string
  /** content of the info panel next to the centre photo (desktop only); the next photos are appended as previews */
  panel?: ReactNode
  interval?: number
  slide?: number
}

/**
 * Steam-style photo stage: the centre photo is vivid and large, the previous / next photos sit grey on both sides and slide
 * in as the centre moves. Photos are never drawn above their own pixel size (the frame is clamped; odd shapes are shown
 * whole), nothing is blurred, only the five photos around the centre are rendered, and each ring is requested only
 * after the one inside it has loaded. Auto-advance pauses for the pointer, keyboard focus, a hidden tab, an open lightbox
 * and the pause button, and is off under prefers-reduced-motion.
 */
export function StageCarousel({ images, thumbs, title, label, panel, interval = STAGE.interval, slide = STAGE.slide }: Props) {
  const n = images.length
  // `pos` only ever counts up or down, so photos keep sliding in one direction while the loop wraps around.
  const [pos, setPos] = useState(0)
  const [playing, setPlaying] = useState(true)
  const [pointerIn, setPointerIn] = useState(false)
  const [focusIn, setFocusIn] = useState(false)
  const [lightbox, setLightbox] = useState(false)
  const [dims, setDims] = useState<Record<number, Dim | null>>({})
  const [tdims, setTdims] = useState<Record<number, Dim>>({})
  // How many full rows of preview thumbnails fit in what is left of the panel (all or nothing: never a cut-off thumbnail).
  const [previewRows, setPreviewRows] = useState(2)
  const previewBoxRef = useRef<HTMLDivElement>(null)
  const rootRef = useRef<HTMLDivElement>(null)
  const hidden = usePageHidden()
  const reduced = useMedia('(prefers-reduced-motion: reduce)')
  const wide = useMedia('(min-width: 1100px)')

  const idx = n ? mod(pos, n) : 0
  const next = n ? mod(idx + 1, n) : 0
  const loaded = (i: number) => i in dims
  const step = useCallback((d: number) => setPos((p) => p + d), [])
  const goTo = useCallback((j: number) => {
    if (!n) return
    let d = mod(j - idx, n)
    if (d > n / 2) d -= n
    setPos((p) => p + d)
  }, [idx, n])
  const swipe = useSwipe(step)

  // Only keyboard focus pauses: a mouse click leaves the button focused, which must not hold the stage still.
  useEffect(() => {
    const host = rootRef.current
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
  const advancing = n > 1 && playing && !inside && !hidden && !reduced && !lightbox && loaded(idx) && loaded(next)
  useEffect(() => {
    if (!advancing) return
    const t = setTimeout(() => setPos((p) => p + 1), interval)
    return () => clearTimeout(t)
  }, [advancing, pos, interval])

  const hasPreviews = panel !== undefined && wide && n > 1
  useLayoutEffect(() => {
    const box = previewBoxRef.current
    if (!hasPreviews || !box) return
    const measure = () => {
      const { width, height } = box.getBoundingClientRect()
      if (!width) return // not laid out (e.g. jsdom): keep the default
      const thumbH = (width - PREVIEW_GAP) / 2 / 1.5
      const rows = height + 0.5 >= 2 * thumbH + PREVIEW_GAP ? 2 : height + 0.5 >= thumbH ? 1 : 0
      setPreviewRows(rows)
    }
    measure()
    if (typeof ResizeObserver !== 'function') return
    const ro = new ResizeObserver(measure)
    ro.observe(box)
    return () => ro.disconnect()
  }, [hasPreviews])

  if (!n) return null

  const slots: Slot[] = []
  slots.push({ key: n === 2 ? `i${idx}` : `p${pos}`, i: idx, off: 0 })
  if (n === 2) {
    // the other photo sits on one side only: right of the first photo, left of the second
    if (loaded(idx)) slots.push({ key: `i${1 - idx}`, i: 1 - idx, off: idx === 0 ? 1 : -1 })
  } else if (n > 2) {
    for (const sign of [-1, 1]) {
      const near = mod(pos + sign, n)
      if (!loaded(idx)) break
      slots.push({ key: `p${pos + sign}`, i: near, off: sign })
      if (loaded(near)) slots.push({ key: `p${pos + 2 * sign}`, i: mod(pos + 2 * sign, n), off: 2 * sign })
    }
  }
  slots.sort((a, b) => a.off - b.off)

  const markLoaded = (i: number, el: HTMLImageElement) => {
    const { naturalWidth: w, naturalHeight: h } = el
    setDims((d) => (d[i] && d[i]!.w === w ? d : { ...d, [i]: w && h ? { w, h } : null }))
  }

  const frameFor = (i: number) => {
    const d = dims[i]
    const ratio = d ? d.w / d.h : 0
    return {
      fit: !d || (ratio >= 1.25 && ratio <= 1.8) ? 'cover' : 'contain',
      max: d ? Math.min(MAX_WIDTH, d.w, Math.floor(d.h * 1.5)) : MAX_WIDTH,
    }
  }

  const showPanel = panel !== undefined && wide
  const previews = n > 1 ? Array.from({ length: Math.min(4, n - 1) }, (_, k) => k + 1) : []
  const thumbList = thumbs && thumbs.length === n ? thumbs : images
  const dotIndexes = n <= DOT_WINDOW ? images.map((_, i) => i) : Array.from({ length: 11 }, (_, k) => mod(idx + k - 5, n))
  const live = playing && !reduced ? 'off' : 'polite'
  const arrowSides = n === 2 ? (idx === 0 ? [1] : [-1]) : n > 2 ? [-1, 1] : []

  return (
    <>
      <div ref={rootRef} className={`stage${n === 1 ? ' stage-single' : ''}`} data-count={n}
        role="region" aria-roledescription="carousel" aria-label={label ?? `Photos of ${title}`}
        style={{ '--stage-slide': `${slide}ms` } as CSSProperties}
        onKeyDown={n > 1 ? arrowKeys(step) : undefined}>
        <div className="stage-block">
          <div className="stage-photos" aria-live={live} {...swipe}>
            {slots.map(({ key, i, off }) => {
              const { fit, max } = frameFor(i)
              const centre = off === 0
              const far = Math.abs(off) > 1
              return (
                <div key={key} className={`stage-slot ${centre ? 'is-centre' : far ? 'is-far' : 'is-side'}`} data-off={off}
                  role="group" aria-roledescription="slide" aria-label={`${i + 1} of ${n}`} aria-hidden={far ? true : undefined}>
                  <div className="stage-frame" data-fit={fit} style={{ maxWidth: `${max}px` }}>
                    <button type="button" className="stage-photo" tabIndex={far ? -1 : undefined}
                      aria-label={centre ? 'View photo full size' : `Show photo ${i + 1} of ${n}`}
                      onClick={centre ? () => setLightbox(true) : () => step(off)}>
                      <img src={images[i]} alt={centre ? title : ''} decoding="async"
                        fetchPriority={centre && pos === 0 ? 'high' : 'auto'}
                        ref={(el) => { if (el?.complete && el.naturalWidth > 0) markLoaded(i, el) }}
                        onLoad={(e) => markLoaded(i, e.currentTarget)} onError={(e) => markLoaded(i, e.currentTarget)} />
                    </button>
                  </div>
                </div>
              )
            })}
            {arrowSides.map((s) => (
              <button key={s} type="button" className={`stage-arrow ${s < 0 ? 'prev' : 'next'}`} aria-label={s < 0 ? 'Previous photo' : 'Next photo'} onClick={() => step(s)}>
                <svg viewBox="0 0 24 48" aria-hidden="true" focusable="false"><path d={s < 0 ? 'M18 6 6 24l12 18' : 'M6 6l12 18L6 42'} /></svg>
              </button>
            ))}
          </div>
          {showPanel && (
            <div className="stage-panel">
              {panel}
              {previews.length > 0 && (
                <div className="stage-previews-box" ref={previewBoxRef}>
                  <div className="stage-previews">
                    {previews.slice(0, previewRows * 2).map((d) => {
                      const j = mod(idx + d, n)
                      const td = tdims[j]
                      return (
                        <button key={d} type="button" className="stage-preview" aria-label={`Show photo ${j + 1} of ${n}`}
                          style={td ? { maxWidth: `${Math.min(td.w, Math.floor(td.h * 1.5))}px` } : undefined} onClick={() => goTo(j)}>
                          <img src={thumbList[j]} alt="" loading="lazy" decoding="async"
                            onLoad={(e) => { const { naturalWidth: w, naturalHeight: h } = e.currentTarget; if (w && h) setTdims((t) => (t[j]?.w === w ? t : { ...t, [j]: { w, h } })) }} />
                        </button>
                      )
                    })}
                  </div>
                </div>
              )}
            </div>
          )}
        </div>
        {n > 1 && (
          <div className="stage-nav">
            {!reduced && (
              <button type="button" className="stage-play" aria-label={playing ? 'Pause slideshow' : 'Play slideshow'}
                onClick={() => { if (!playing) setFocusIn(false); setPlaying((p) => !p) }}>
                <span aria-hidden="true">{playing ? '\u275A\u275A' : '\u25B6'}</span>
              </button>
            )}
            <span className="stage-dots">
              {dotIndexes.map((i) => (
                <button key={i} type="button" className={`stage-dot${i === idx ? ' is-current' : ''}`} aria-label={`Show photo ${i + 1}`}
                  aria-current={i === idx ? 'true' : undefined} onClick={() => goTo(i)}><i /></button>
              ))}
            </span>
            <span className="stage-count" aria-hidden="true">{idx + 1} / {n}</span>
          </div>
        )}
      </div>
      <Lightbox open={lightbox} onClose={() => setLightbox(false)} images={images} sel={idx} step={step} title={title} loop />
    </>
  )
}
