import type { ReactNode } from 'react'
import { Slideshow, STOCK_SLIDES } from './Slideshow'

// Same three photos as the home hero.
export const STOCK_PHOTOS = ['/assets/luxury-hero-2.jpg', '/assets/luxury-hero-3.jpg', '/assets/luxury-hero-1.jpg']

/**
 * Photo band shared by every inner page. The site header sits transparently on top of it, exactly like the home hero.
 * - `images`: those photos as a decorative slideshow (the rental application page passes the listing's first photo, so it is static)
 * - `still`: one static stock photo (staff / admin / login / apply / 404 / loading placeholders)
 * - otherwise: the home hero's three-photo slideshow, starting on a different photo per page via `variant`
 */
export function PageHero({ eyebrow, title, children, images, still = false, variant = 0, className = '' }: {
  eyebrow?: string
  title: ReactNode
  children?: ReactNode
  images?: string[]
  still?: boolean
  variant?: number
  className?: string
}) {
  const start = variant % STOCK_PHOTOS.length
  const slideshow = images && images.length > 0
    ? <Slideshow key={images.join('|')} images={images} />
    : still
      ? <Slideshow images={[STOCK_PHOTOS[start]]} />
      : <Slideshow images={STOCK_PHOTOS} start={start} interval={STOCK_SLIDES.interval} fade={STOCK_SLIDES.fade} zoom={STOCK_SLIDES.zoom} />
  return (
    <section className={`page-hero ${className}`}>
      {slideshow}
      <div className="page-hero-inner">
        {eyebrow && <p className="eyebrow">{eyebrow}</p>}
        <h1>{title}</h1>
        {children}
      </div>
    </section>
  )
}
