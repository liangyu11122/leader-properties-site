import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode, type FormEvent } from 'react'
import { api } from './api'
import { Link } from 'react-router-dom'
import { applyUrl } from './util'

interface EnquiryTarget { kind: 'property' | 'agent'; id?: string; label?: string; applyTo?: number }

interface Ctx {
  openEnquiry: (t: EnquiryTarget) => void
  toggleFavourite: (id: string) => void
  isFavourite: (id: string) => boolean
  site?: import('./api').SiteInfo
}

const AppContext = createContext<Ctx>(null!)
export const useApp = () => useContext(AppContext)

export function AppProvider({ children, site: siteProp }: { children: ReactNode; site?: import('./api').SiteInfo }) {
  const [enquiry, setEnquiry] = useState<EnquiryTarget | null>(null)
  const [bookmark, setBookmark] = useState<{ added: boolean } | null>(null)
  const [loadedSite, setLoadedSite] = useState<import('./api').SiteInfo | undefined>()
  const site = siteProp ?? loadedSite
  const [favs, setFavs] = useState<string[]>(() => {
    try { return JSON.parse(localStorage.getItem('favourites') ?? '[]') } catch { return [] }
  })

  // agency details and the agent directory (built from the feed) come from the API
  useEffect(() => {
    if (siteProp) return
    let live = true
    api.site().then((s) => { if (live) setLoadedSite(s) }, () => { /* pages render without the team until the API answers */ })
    return () => { live = false }
  }, [siteProp])

  useEffect(() => localStorage.setItem('favourites', JSON.stringify(favs)), [favs])

  const toggleFavourite = useCallback((id: string) => {
    setFavs((cur) => {
      const added = !cur.includes(id)
      setBookmark({ added })
      return added ? [...cur, id] : cur.filter((x) => x !== id)
    })
  }, [])

  const value = useMemo<Ctx>(() => ({
    openEnquiry: setEnquiry, toggleFavourite, isFavourite: (id) => favs.includes(id), site,
  }), [favs, toggleFavourite, site])

  return (
    <AppContext.Provider value={value}>
      {children}
      <EnquiryModal target={enquiry} onClose={() => setEnquiry(null)} />
      <BookmarkModal state={bookmark} onClose={() => setBookmark(null)} />
    </AppContext.Provider>
  )
}

function useDialog(open: boolean, onClose: () => void) {
  const ref = useRef<HTMLDialogElement>(null)
  useEffect(() => {
    const d = ref.current
    if (!d) return
    if (open && !d.open) { d.showModal(); document.body.classList.add('modal-open') }
    if (!open && d.open) d.close()
    if (!open) document.body.classList.remove('modal-open')
  }, [open])
  useEffect(() => {
    const d = ref.current
    if (!d) return
    const h = () => { document.body.classList.remove('modal-open'); onClose() }
    d.addEventListener('close', h)
    return () => d.removeEventListener('close', h)
  }, [onClose])
  return ref
}

function EnquiryModal({ target, onClose }: { target: EnquiryTarget | null; onClose: () => void }) {
  const ref = useDialog(target != null, onClose)
  const [state, setState] = useState<'idle' | 'sending' | 'done' | string>('idle')

  useEffect(() => { if (target) setState('idle') }, [target])

  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    if (!target) return
    const f = new FormData(e.currentTarget)
    const g = (k: string) => (f.get(k) as string | null)?.trim() ?? ''
    setState('sending')
    try {
      await api.enquire({
        kind: target.kind, propertyId: target.kind === 'property' ? target.id : undefined,
        agentId: target.kind === 'agent' ? target.id : undefined,
        firstName: g('firstname'), lastName: g('lastname'), email: g('email'), phone: g('phone'), message: g('comment'),
      })
      setState('done')
    } catch (err) {
      setState((err as Error).message || 'Could not send your enquiry.')
    }
  }

  return (
    <dialog className="modal" ref={ref} onClick={(e) => e.target === ref.current && ref.current?.close()}>
      <button className="modal-close" type="button" aria-label="Close" onClick={() => ref.current?.close()}>Close</button>
      {state === 'done' ? (
        <div className="contact-form modal-form">
          <h2>Thank you</h2>
          <p>Your enquiry has been sent. A member of the Leader Properties team will be in touch shortly.</p>
          <button className="btn btn-primary" type="button" onClick={() => ref.current?.close()}>Close</button>
        </div>
      ) : (
        <form className="contact-form modal-form" onSubmit={submit}>
          <h2>Email Agent</h2>
          {target?.label && <p className="address">{target.label}</p>}
          {target?.applyTo != null && (
            <p className="modal-apply">
              <span>Applying to rent?</span>
              <Link className="btn btn-primary" to={applyUrl(target.applyTo)} onClick={() => ref.current?.close()}>Apply online</Link>
            </p>
          )}
          <div className="two-col">
            <label><span>First Name</span><input name="firstname" required autoComplete="given-name" /></label>
            <label><span>Last Name</span><input name="lastname" required autoComplete="family-name" /></label>
          </div>
          <label><span>Phone</span><input name="phone" type="tel" required autoComplete="tel" /></label>
          <label><span>Email</span><input name="email" type="email" required autoComplete="email" /></label>
          <label><span>{target?.kind === 'agent' ? 'Enquiry' : 'Comments'}</span><textarea name="comment" rows={4} required /></label>
          {state !== 'idle' && state !== 'sending' && <p className="form-error" role="alert">{state}</p>}
          <button className="btn btn-primary" type="submit" disabled={state === 'sending'}>{state === 'sending' ? 'Sending…' : 'Submit'}</button>
        </form>
      )}
    </dialog>
  )
}

function BookmarkModal({ state, onClose }: { state: { added: boolean } | null; onClose: () => void }) {
  const ref = useDialog(state != null, onClose)
  return (
    <dialog className="modal compact-modal" ref={ref} onClick={(e) => e.target === ref.current && ref.current?.close()}>
      <button className="modal-close" type="button" aria-label="Close" onClick={() => ref.current?.close()}>Close</button>
      <h2>Bookmark Property</h2>
      <p>{state?.added === false ? 'This listing has been removed from your saved list.' : 'This listing has been added to your saved list.'}</p>
    </dialog>
  )
}
