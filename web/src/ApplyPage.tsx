import { useRef, useState, type FormEvent } from 'react'
import { Link, useParams } from 'react-router-dom'
import { api } from './api'
import { ErrorMsg, Loading, NotFound } from './Cards'
import { PageHero } from './PageHero'
import { useAsync } from './util'

const MAX_FILES = 10
const MAX_FILE = 10 * 1024 * 1024
const MAX_TOTAL = 15 * 1024 * 1024
const ALLOWED = ['.pdf', '.jpg', '.jpeg', '.png']

const size = (n: number) => (n >= 1024 * 1024 ? `${(n / 1024 / 1024).toFixed(1)} MB` : `${Math.max(1, Math.round(n / 1024))} KB`)

export function ApplyPage() {
  const { id = '' } = useParams()
  const { data: p, error, loading, notFound, retry } = useAsync(() => api.property(id), [id])
  const [files, setFiles] = useState<File[]>([])
  const [fileError, setFileError] = useState('')
  const [pets, setPets] = useState(false)
  const [busy, setBusy] = useState(false)
  const [formError, setFormError] = useState('')
  const [fieldErrors, setFieldErrors] = useState<Record<string, string>>({})
  const [reference, setReference] = useState('')
  const picker = useRef<HTMLInputElement>(null)

  if (notFound) return <NotFound what="property" />
  if (error) return <div className="detail-page"><PageHero still title="Apply" /><ErrorMsg error={error} onRetry={retry} /></div>
  if (loading && !p) return <div className="detail-page"><PageHero still title="Apply" /><Loading /></div>
  if (!p) return null

  const open = p.listingType === 'rent' && p.status === 'current'
  const err = (k: string) => fieldErrors[k] && <small className="field-error" role="alert">{fieldErrors[k]}</small>

  function addFiles(list: FileList | null) {
    if (!list) return
    const next = [...files]
    let msg = ''
    for (const f of Array.from(list)) {
      const ext = f.name.slice(f.name.lastIndexOf('.')).toLowerCase()
      if (!ALLOWED.includes(ext)) { msg = `'${f.name}' is not allowed. Only PDF, JPG and PNG files can be uploaded.`; continue }
      if (f.size > MAX_FILE) { msg = `'${f.name}' is larger than 10 MB.`; continue }
      if (next.length >= MAX_FILES) { msg = `You can attach at most ${MAX_FILES} files.`; break }
      if (next.reduce((s, x) => s + x.size, 0) + f.size > MAX_TOTAL) { msg = 'Files may total at most 15 MB.'; continue }
      next.push(f)
    }
    setFiles(next)
    setFileError(msg)
    if (picker.current) picker.current.value = ''
  }

  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    setBusy(true); setFormError(''); setFieldErrors({})
    const form = new FormData(e.currentTarget)
    form.delete('documents')
    files.forEach((f) => form.append('documents', f, f.name))
    form.set('hasPets', pets ? 'true' : 'false')
    form.set('privacyAccepted', form.get('privacyAccepted') ? 'true' : 'false')
    try {
      const r = await api.apply(p!.id, form)
      setReference(r.reference)
      window.scrollTo({ top: 0, behavior: 'smooth' })
    } catch (ex) {
      setFormError((ex as Error).message)
      setFieldErrors((ex as { fields?: Record<string, string> }).fields ?? {})
    } finally { setBusy(false) }
  }

  if (reference) {
    return (
      <div className="detail-page">
        <PageHero still eyebrow="Application received" title="Thank you for applying" variant={2}><p>{p.fullAddress}</p></PageHero>
        <section className="apply-page apply-done">
          <h2>Your application has been sent</h2>
          <p>Your reference is <strong className="apply-ref">{reference}</strong>. Please quote it if you contact us. The listing agent will be in touch using the details you provided.</p>
          <p><Link className="btn btn-primary" to={`/property/${p.id}`}>Back to the property</Link> <Link className="btn btn-ghost dark" to="/rent">More rentals</Link></p>
        </section>
      </div>
    )
  }

  return (
    <div className="detail-page">
      <PageHero eyebrow="Rental application" title="Apply for this property" images={p.images.slice(0, 1)}><p>{p.fullAddress}</p></PageHero>
      <section className="apply-page">
        <p className="breadcrumb"><Link to={`/property/${p.id}`}>← Back to the property</Link></p>
        {!open ? (
          <p className="form-error">Applications are only accepted for current rental listings.</p>
        ) : (
          <form className="contact-form apply-form" onSubmit={submit} noValidate>
            <h2>Your details</h2>
            <label><span>Full name *</span><input name="fullName" required autoComplete="name" maxLength={120} />{err('fullName')}</label>
            <div className="two-col">
              <label><span>Email *</span><input name="email" type="email" required autoComplete="email" />{err('email')}</label>
              <label><span>Mobile *</span><input name="mobile" type="tel" required autoComplete="tel" />{err('mobile')}</label>
            </div>
            <label><span>Current address</span><input name="currentAddress" autoComplete="street-address" maxLength={300} />{err('currentAddress')}</label>

            <h2>The tenancy</h2>
            <div className="two-col">
              <label><span>Preferred move-in date</span><input name="moveInDate" type="date" />{err('moveInDate')}</label>
              <label><span>Lease term</span>
                <select name="leaseTerm" defaultValue="12 months"><option>6 months</option><option>12 months</option><option>24 months</option><option>Other</option></select>
              </label>
            </div>
            <div className="two-col">
              <label><span>Adults</span><input name="adults" type="number" min={1} max={20} defaultValue={1} />{err('adults')}</label>
              <label><span>Children</span><input name="children" type="number" min={0} max={20} defaultValue={0} />{err('children')}</label>
            </div>
            <label className="check"><input type="checkbox" checked={pets} onChange={(e) => setPets(e.target.checked)} /> <span>I have pets</span></label>
            {pets && <label><span>Pet details</span><input name="petDetails" maxLength={500} placeholder="Type, breed, number" />{err('petDetails')}</label>}

            <h2>Employment &amp; inspection</h2>
            <div className="two-col">
              <label><span>Employment status</span>
                <select name="employmentStatus" defaultValue=""><option value="">Select…</option><option>Full-time</option><option>Part-time</option><option>Casual</option><option>Self-employed</option><option>Student</option><option>Retired</option><option>Other</option></select>
              </label>
              <label><span>Employer</span><input name="employer" maxLength={200} /></label>
            </div>
            <div className="two-col">
              <label><span>Weekly income (AUD, optional)</span><input name="weeklyIncome" type="number" min={0} step="1" />{err('weeklyIncome')}</label>
              <label><span>Have you inspected the property?</span>
                <select name="hasInspected" defaultValue=""><option value="">Prefer not to say</option><option value="true">Yes</option><option value="false">Not yet</option></select>
              </label>
            </div>
            <label><span>Inspection date (if yes)</span><input name="inspectedOn" type="date" />{err('inspectedOn')}</label>
            <label><span>Anything else the agent should know?</span><textarea name="notes" rows={4} maxLength={4000} />{err('notes')}</label>

            <h2>Supporting documents</h2>
            <div className="attach-checklist" data-testid="attach-checklist">
              <p><strong>What to attach</strong></p>
              <ul>
                <li><strong>Photo ID</strong> &ndash; driver licence or passport.</li>
                <li><strong>Proof of income</strong> &ndash; recent payslips, an employment letter or bank statements.</li>
                <li><strong>References</strong> &ndash; a previous landlord or agent, and an employer or personal referee.</li>
              </ul>
            </div>
            <p className="muted">PDF, JPG or PNG; up to {MAX_FILES} files, 10 MB each, 15 MB in total. You can submit without them and send them later, but attaching them speeds up the review.</p>
            <div className="file-pick">
              <input ref={picker} className="visually-hidden" id="docs" type="file" multiple accept=".pdf,.jpg,.jpeg,.png,application/pdf,image/jpeg,image/png" onChange={(e) => addFiles(e.target.files)} />
              <label htmlFor="docs" className="btn btn-ghost dark">Choose files…</label>
            </div>
            {files.length > 0 && (
              <ul className="file-list">
                {files.map((f, i) => (
                  <li key={`${f.name}-${i}`}><span>{f.name} <em>{size(f.size)}</em></span>
                    <button type="button" className="link-btn" onClick={() => setFiles(files.filter((_, j) => j !== i))} aria-label={`Remove ${f.name}`}>Remove</button></li>
                ))}
              </ul>
            )}
            {fileError && <small className="field-error" role="alert">{fileError}</small>}
            {err('documents')}

            {/* honeypot: hidden from people, bots tend to fill it */}
            <label className="visually-hidden" aria-hidden="true">Website<input name="website" tabIndex={-1} autoComplete="off" /></label>

            <label className="check privacy">
              <input name="privacyAccepted" type="checkbox" required />
              <span>I have read the <Link to="/privacy" target="_blank">privacy collection notice</Link> and consent to Leader Properties collecting and using my personal information, including the documents I attach, to assess this application. *</span>
            </label>
            {err('privacyAccepted')}

            {formError && <p className="form-error" role="alert">{formError}</p>}
            <button className="btn btn-primary btn-apply" type="submit" disabled={busy}>{busy ? 'Sending…' : 'Submit application'}</button>
          </form>
        )}
      </section>
    </div>
  )
}
