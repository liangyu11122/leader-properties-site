import { useEffect, useState, type FormEvent } from 'react'
import { Link } from 'react-router-dom'
import { api, type SuburbSummary } from './api'
import { Field } from './SettingsField'

interface Form { summary: string; population: string; medianAge: string; ownerOccupied: string; renters: string; highlights: string }

const empty: Form = { summary: '', population: '', medianAge: '', ownerOccupied: '', renters: '', highlights: '' }
const num = (s: string) => (s.trim() === '' ? null : Number(s))
const bad = (s: string) => s.trim() !== '' && !Number.isFinite(Number(s))

/** Admin-only: the editorial text and neighbourhood figures shown on a suburb page. */
export function SuburbProfileSection() {
  const [suburbs, setSuburbs] = useState<SuburbSummary[]>()
  const [slug, setSlug] = useState('')
  const [form, setForm] = useState<Form>(empty)
  const [loading, setLoading] = useState(false)
  const [busy, setBusy] = useState(false)
  const [failure, setFailure] = useState('')
  const [message, setMessage] = useState('')

  useEffect(() => { api.suburbs().then((s) => setSuburbs([...s].sort((a, b) => a.suburb.localeCompare(b.suburb))), (e) => setFailure((e as Error).message)) }, [])

  async function choose(next: string) {
    setSlug(next); setMessage(''); setFailure('')
    if (!next) { setForm(empty); return }
    setLoading(true)
    try {
      const d = await api.suburb(next)
      const p = d.profile
      setForm(p ? {
        summary: p.summary ?? '', population: p.population?.toString() ?? '', medianAge: p.medianAge?.toString() ?? '',
        ownerOccupied: p.ownerOccupiedPercent?.toString() ?? '', renters: p.rentersPercent?.toString() ?? '', highlights: p.highlights.join('\n'),
      } : empty)
    } catch (err) { setFailure((err as Error).message) } finally { setLoading(false) }
  }

  const current = suburbs?.find((s) => s.slug === slug)
  const set = <K extends keyof Form>(k: K, v: string) => setForm({ ...form, [k]: v })
  const invalid = bad(form.population) || bad(form.medianAge) || bad(form.ownerOccupied) || bad(form.renters)

  async function save(e: FormEvent) {
    e.preventDefault()
    if (!current) return
    setBusy(true); setFailure(''); setMessage('')
    try {
      await api.saveSuburbProfile(current.slug, {
        suburb: current.suburb, state: current.state, postcode: current.postcode,
        summary: form.summary.trim() || null, population: num(form.population), medianAge: num(form.medianAge),
        ownerOccupiedPercent: num(form.ownerOccupied), rentersPercent: num(form.renters),
        highlights: form.highlights.split('\n').map((h) => h.trim()).filter(Boolean),
      })
      setMessage(`Saved ${current.suburb}.`)
    } catch (err) { setFailure((err as Error).message) } finally { setBusy(false) }
  }

  return (
    <section className="settings-section" id="suburbs" aria-labelledby="suburbs-h">
      <h2 id="suburbs-h">Suburb information</h2>
      <p className="muted">The description and neighbourhood figures shown on each suburb page. Listing counts and prices come from the feed automatically.</p>
      <form className="settings-form" onSubmit={save} noValidate>
        <div className="settings-grid">
          <Field label="Suburb">
            <select value={slug} onChange={(e) => choose(e.target.value)} disabled={!suburbs}>
              <option value="">{suburbs ? 'Choose a suburb…' : 'Loading…'}</option>
              {suburbs?.map((s) => <option key={s.slug} value={s.slug}>{s.suburb} {s.state} {s.postcode}</option>)}
            </select>
          </Field>
        </div>
        {current && (
          <>
            {loading ? <p className="muted">Loading…</p> : (
              <>
                <label>
                  Summary
                  <textarea rows={4} value={form.summary} onChange={(e) => set('summary', e.target.value)} maxLength={2000} />
                </label>
                <div className="settings-grid">
                  <Field label="Population" error={bad(form.population) ? 'Enter a number.' : undefined}><input inputMode="numeric" value={form.population} onChange={(e) => set('population', e.target.value)} /></Field>
                  <Field label="Median age" error={bad(form.medianAge) ? 'Enter a number.' : undefined}><input inputMode="decimal" value={form.medianAge} onChange={(e) => set('medianAge', e.target.value)} /></Field>
                  <Field label="Owner-occupied (%)" error={bad(form.ownerOccupied) ? 'Enter a number.' : undefined}><input inputMode="decimal" value={form.ownerOccupied} onChange={(e) => set('ownerOccupied', e.target.value)} /></Field>
                  <Field label="Renters (%)" error={bad(form.renters) ? 'Enter a number.' : undefined}><input inputMode="decimal" value={form.renters} onChange={(e) => set('renters', e.target.value)} /></Field>
                </div>
                <label>
                  Highlights (one per line)
                  <textarea rows={4} value={form.highlights} onChange={(e) => set('highlights', e.target.value)} />
                </label>
              </>
            )}
            {failure && <p className="form-error" role="alert">{failure}</p>}
            {message && <p className="form-ok" role="status">{message}</p>}
            <div className="admin-bar">
              <button className="btn btn-primary" type="submit" disabled={busy || loading || invalid}>{busy ? 'Saving…' : 'Save suburb information'}</button>
              <Link className="btn btn-ghost dark" to={`/suburb/${current.slug}`}>View the suburb page</Link>
            </div>
          </>
        )}
        {!current && failure && <p className="form-error" role="alert">{failure}</p>}
      </form>
    </section>
  )
}
