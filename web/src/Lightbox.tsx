import { useEffect, useRef, type KeyboardEvent, type TouchEvent } from 'react'

/** Swipe left/right (ignores short or mostly vertical drags). */
export function useSwipe(step: (delta: number) => void) {
  const start = useRef<{ x: number; y: number } | null>(null)
  return {
    onTouchStart: (e: TouchEvent) => { const t = e.touches[0]; start.current = { x: t.clientX, y: t.clientY } },
    onTouchEnd: (e: TouchEvent) => {
      const s = start.current; start.current = null
      if (!s) return
      const t = e.changedTouches[0]
      const dx = t.clientX - s.x, dy = t.clientY - s.y
      if (Math.abs(dx) > 50 && Math.abs(dx) > Math.abs(dy) * 1.5) step(dx < 0 ? 1 : -1)
    },
  }
}

export function arrowKeys(step: (delta: number) => void) {
  return (e: KeyboardEvent) => {
    if (e.key === 'ArrowRight') { e.preventDefault(); step(1) } else if (e.key === 'ArrowLeft') { e.preventDefault(); step(-1) }
  }
}

/** The whole, uncropped photo on a plain dark background, never scaled above its natural size. `loop` keeps both arrows enabled. */
export function Lightbox({ open, onClose, images, sel, step, title, loop = false }: {
  open: boolean; onClose: () => void; images: string[]; sel: number; step: (d: number) => void; title: string; loop?: boolean
}) {
  const ref = useRef<HTMLDialogElement>(null)
  const swipe = useSwipe(step)
  useEffect(() => {
    const d = ref.current
    if (!d) return
    if (open && !d.open) { d.showModal(); document.body.classList.add('modal-open') }
    if (!open && d.open) d.close()
  }, [open])
  useEffect(() => {
    const d = ref.current
    if (!d) return
    const h = () => { document.body.classList.remove('modal-open'); onClose() }
    d.addEventListener('close', h)
    return () => d.removeEventListener('close', h)
  }, [onClose])
  // Leaving the page with the lightbox open must not leave the page scroll locked.
  useEffect(() => () => document.body.classList.remove('modal-open'), [])

  return (
    <dialog ref={ref} className="lightbox" aria-label={`Photo ${sel + 1} of ${images.length}, full size`}
      onKeyDown={arrowKeys(step)} {...swipe}
      onClick={(e) => { if (e.target === ref.current || (e.target as HTMLElement).classList.contains('lightbox-stage')) ref.current?.close() }}>
      {open && (
        <div className="lightbox-stage">
          <img src={images[sel]} alt={title} decoding="async" />
        </div>
      )}
      <button type="button" className="lightbox-close" aria-label="Close" onClick={() => ref.current?.close()}>×</button>
      {images.length > 1 && <>
        <button type="button" className="lightbox-arrow prev" disabled={!loop && sel === 0} onClick={() => step(-1)} aria-label="Previous photo in full size">‹</button>
        <button type="button" className="lightbox-arrow next" disabled={!loop && sel === images.length - 1} onClick={() => step(1)} aria-label="Next photo in full size">›</button>
        <span className="lightbox-count" aria-hidden="true">{sel + 1} / {images.length}</span>
      </>}
    </dialog>
  )
}
