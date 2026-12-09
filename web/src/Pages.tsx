import { useEffect, useState, type FormEvent } from 'react'
import { Link, Navigate } from 'react-router-dom'
import { api, type MailStatus, type NearbyAdminStatus, type SyncRun, type SyncStatus } from './api'
import { useApp } from './AppContext'
import { useAuth } from './AuthContext'
import { AgentCard } from './Cards'
import { PageHero } from './PageHero'
import { formatPhone, telHref } from './util'

export function About() {
  return (
    <>
      <PageHero eyebrow="About Us" title="Leader Properties Real Estate" variant={0}>
        <p>Specialists in real estate across New South Wales, based in Burwood and supported by a multilingual local team.</p>
        <Link className="btn btn-primary" to="/agents">Meet the team</Link>
      </PageHero>
      <section className="values-grid">
        <article><span>01</span><h2>Local knowledge</h2><p>Strong focus across Burwood, Croydon, Strathfield and greater Sydney corridors.</p></article>
        <article><span>02</span><h2>Property marketing</h2><p>Listings are structured around photography, clarity and buyer-ready details.</p></article>
        <article><span>03</span><h2>Full service</h2><p>Sales, leasing, commercial and property management journeys remain connected.</p></article>
      </section>
    </>
  )
}

export function Privacy() {
  return (
    <>
      <PageHero eyebrow="Privacy" title="Privacy collection notice" variant={2} />
      <section className="prose-page">
        <p className="muted"><strong>Placeholder text.</strong> The agency's legal team must review and replace this notice before the site goes live.</p>
        <h2>What we collect</h2>
        <p>When you send an enquiry or a rental application we collect the details you enter (such as your name, email, phone number, employment and income information) and any documents you attach (such as identification, payslips and references).</p>
        <h2>Why we collect it</h2>
        <p>We use this information to respond to your enquiry, to assess your rental application, to contact you about the property, and to meet our legal obligations as a real estate agency.</p>
        <h2>Who sees it</h2>
        <p>Your information is emailed to the listing agent and the agency. It may be shared with the property owner or their representative for the purpose of assessing your application. Application documents are not published on this website.</p>
        <h2>Storage and access</h2>
        <p>Application details are stored securely and attachments are removed from our server once the email has been delivered. You may ask to access or correct your information by contacting us.</p>
        <h2>Contact</h2>
        <p><Link to="/contact">Contact us</Link> with any privacy questions.</p>
      </section>
    </>
  )
}

export function Agents() {
  const { site } = useApp()
  return (
    <>
      <PageHero eyebrow="Our Agents" title="People first. Data supported." variant={1}>
        <p>Meet the Leader Properties sales and property management team.</p>
      </PageHero>
      <section className="section-wrap">
        <div className="agent-grid">{site?.team.map((a) => <AgentCard key={a.id} a={a} />)}</div>
      </section>
    </>
  )
}

export function Contact() {
  const { site } = useApp()
  const [state, setState] = useState<'idle' | 'sending' | 'sent'>('idle')
  const [error, setError] = useState('')
  const c = site?.contact

  async function submit(e: FormEvent<HTMLFormElement>) {
    e.preventDefault()
    const form = e.currentTarget
    const f = new FormData(form)
    const v = (k: string) => String(f.get(k) ?? '')
    setState('sending'); setError('')
    try {
      await api.enquire({ kind: 'contact', firstName: v('first'), lastName: v('last'), email: v('email'), phone: v('phone'), message: v('message') })
      form.reset(); setState('sent')
    } catch (err) {
      setError((err as Error).message); setState('idle')
    }
  }

  return (
    <>
    <PageHero eyebrow="Contact us" title="Talk to us today." variant={2}>
      <p>Ask a question, request an inspection or tell us what you are looking for.</p>
    </PageHero>
    <div className="contact-layout">
      <aside>
        <h2>Leader Properties</h2>
        <dl>
          <dt>Address</dt>
          <dd>{c?.address ?? 'Suite 201/180-186 Burwood Road, Burwood NSW 2134'}</dd>
          <dt>Phone</dt>
          <dd><a href={telHref(c?.phone ?? '0297455038')}>{formatPhone(c?.phone ?? '0297455038')}</a></dd>
          <dt>Email</dt>
          <dd><a href={`mailto:${c?.email ?? 'reception@leaderproperties.com.au'}`}>{c?.email ?? 'reception@leaderproperties.com.au'}</a></dd>
        </dl>
      </aside>
      <form className="contact-form" onSubmit={submit}>
        <h2>Send us a message</h2>
        <div className="two-col">
          <label><span>First Name</span><input name="first" autoComplete="given-name" required /></label>
          <label><span>Last Name</span><input name="last" autoComplete="family-name" required /></label>
        </div>
        <label><span>Email</span><input name="email" type="email" autoComplete="email" required /></label>
        <label><span>Phone</span><input name="phone" type="tel" autoComplete="tel" required /></label>
        <label><span>Message</span><textarea name="message" rows={6} required /></label>
        {error && <p className="form-error" role="alert">{error}</p>}
        {state === 'sent' && <p className="form-ok" role="status">Thanks – your message has been received. We'll be in touch shortly.</p>}
        <button className="btn btn-primary" type="submit" disabled={state === 'sending'}>{state === 'sending' ? 'Sending…' : 'Send'}</button>
      </form>
    </div>
    </>
  )
}

const when = (s: string | null) => (s ? new Date(s + (s.endsWith('Z') ? '' : 'Z')).toLocaleString('en-AU') : '—')

export function StaffLogin() {
  const { ready, isAdmin, isStaff, login } = useAuth()
  const [username, setUsername] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  if (ready && isStaff) return <Navigate to={isAdmin ? '/admin' : '/'} replace />

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true); setError('')
    try { await login(username, password) } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }

  return (
    <>
    <PageHero still eyebrow="Staff only" title="Staff login" variant={0} />
    <div className="admin-page staff-login">
      <form onSubmit={submit} className="login-form">
        <label>Email or username<input autoComplete="username" value={username} onChange={(e) => setUsername(e.target.value)} required /></label>
        <label>Password<input type="password" autoComplete="current-password" value={password} onChange={(e) => setPassword(e.target.value)} required /></label>
        {error && <p className="form-error" role="alert">{error}</p>}
        <button className="btn btn-primary" type="submit" disabled={busy}>{busy ? 'Signing in…' : 'Sign in'}</button>
      </form>
    </div>
    </>
  )
}

export function ChangePassword() {
  const { ready, isStaff, mustChangePassword, changePassword } = useAuth()
  const [current, setCurrent] = useState('')
  const [next, setNext] = useState('')
  const [again, setAgain] = useState('')
  const [error, setError] = useState('')
  const [done, setDone] = useState(false)
  const [busy, setBusy] = useState(false)

  if (!ready) return null
  if (!isStaff && !mustChangePassword) return <Navigate to="/staff-login" replace />

  async function submit(e: FormEvent) {
    e.preventDefault()
    setError(''); setDone(false)
    if (next !== again) { setError('The new passwords do not match.'); return }
    setBusy(true)
    try {
      await changePassword(current, next)
      setCurrent(''); setNext(''); setAgain(''); setDone(true)
    } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }

  return (
    <>
    <PageHero still eyebrow="Staff only" title="Change password" variant={0} />
    <div className="admin-page">
      {mustChangePassword && <p role="status">You are using a temporary password. Choose your own password to continue.</p>}
      <form onSubmit={submit} className="login-form account-form">
        <label>Current password<input type="password" autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.target.value)} required /></label>
        <label>New password<input type="password" autoComplete="new-password" value={next} onChange={(e) => setNext(e.target.value)} required minLength={10} /></label>
        <label>Repeat new password<input type="password" autoComplete="new-password" value={again} onChange={(e) => setAgain(e.target.value)} required minLength={10} /></label>
        <p className="hint">At least 10 characters, not a common password, and not your email address.</p>
        {error && <p className="form-error" role="alert">{error}</p>}
        {done && <p className="form-ok" role="status">Password changed.</p>}
        <button className="btn btn-primary" type="submit" disabled={busy}>{busy ? 'Saving…' : 'Change password'}</button>
      </form>
    </div>
    </>
  )
}

export function Setup() {
  const { ready, isAdmin, setup } = useAuth()
  const [available, setAvailable] = useState<boolean>()
  const [token] = useState(() => new URLSearchParams(window.location.hash.replace(/^#/, '')).get('token') ?? '')
  const [displayName, setDisplayName] = useState('')
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  useEffect(() => {
    // The token only ever lives in the fragment; drop it from the address bar and history.
    if (window.location.hash) window.history.replaceState(null, '', window.location.pathname)
    api.setupStatus().then((s) => setAvailable(s.available), () => setAvailable(false))
  }, [])

  if (ready && isAdmin) return <Navigate to="/admin" replace />

  async function submit(e: FormEvent) {
    e.preventDefault()
    setBusy(true); setError('')
    try { await setup({ token, displayName, email, password }) } catch (err) { setError((err as Error).message) } finally { setBusy(false) }
  }

  return (
    <>
    <PageHero still eyebrow="One-time setup" title="Create the first administrator" variant={0} />
    <div className="admin-page">
      {available === undefined && <p className="muted">Checking…</p>}
      {available === false && <p role="status">Setup is not available. If an administrator already exists, sign in from the staff login page.</p>}
      {available && !token && <p className="form-error" role="alert">This page needs the full setup link (it ends with #token=…). Open the link you were given.</p>}
      {available && token && (
        <form onSubmit={submit} className="login-form account-form">
          <label>Your name<input autoComplete="name" value={displayName} onChange={(e) => setDisplayName(e.target.value)} required maxLength={80} /></label>
          <label>Email (your login)<input type="email" autoComplete="username" value={email} onChange={(e) => setEmail(e.target.value)} required /></label>
          <label>Password<input type="password" autoComplete="new-password" value={password} onChange={(e) => setPassword(e.target.value)} required minLength={10} /></label>
          <p className="hint">At least 10 characters. This link stops working as soon as the administrator exists.</p>
          {error && <p className="form-error" role="alert">{error}</p>}
          <button className="btn btn-primary" type="submit" disabled={busy}>{busy ? 'Creating…' : 'Create administrator'}</button>
        </form>
      )}
    </div>
    </>
  )
}

function MailPanel() {
  const [m, setM] = useState<MailStatus>()
  const [to, setTo] = useState('')
  const [msg, setMsg] = useState('')
  const [busy, setBusy] = useState(false)
  const load = async () => { try { setM(await api.mailStatus()) } catch (e) { setMsg((e as Error).message) } }
  useEffect(() => { load() }, [])
  async function run(fn: () => Promise<string>) {
    setBusy(true); setMsg('')
    try { setMsg(await fn()) } catch (e) { setMsg((e as Error).message) } finally { setBusy(false); load() }
  }
  if (!m) return msg ? <p className="form-error">{msg}</p> : null
  return (
    <section className="admin-mail">
      <h2>Email</h2>
      <p>Mode: <strong>{m.mode}</strong>{m.mode === 'Smtp' ? (m.smtpConfigured ? `, SMTP ${m.smtpHost}:${m.smtpPort} configured` : ', SMTP NOT configured') : m.mode === 'Pickup' ? ' (messages are written as .eml files, nothing is sent)' : ''}
        {m.redirectAllTo ? `. All mail is redirected to ${m.redirectAllTo}` : ''}</p>
      <p>Default recipient: {m.defaultTo} · From: {m.from}</p>
      <p><strong>{m.pending}</strong> pending · <strong>{m.sent}</strong> sent · <strong className={m.failed ? 'form-error' : undefined}>{m.failed}</strong> failed</p>
      <div className="admin-bar">
        <input type="email" placeholder="Test recipient (optional)" value={to} onChange={(e) => setTo(e.target.value)} />
        <button className="btn btn-primary" type="button" disabled={busy} onClick={() => run(async () => { const r = await api.mailTest(to || undefined); return r.status === 'Sent' ? 'Test email sent.' : `Test email ${r.status}: ${r.lastError ?? ''}` })}>Send test email</button>
        <button className="btn btn-ghost dark" type="button" disabled={busy || !m.failed} onClick={() => run(async () => `Retrying ${(await api.mailRetry()).retried} message(s)` )}>Retry failed</button>
      </div>
      {msg && <p className="form-ok" role="status">{msg}</p>}
      <div className="table-scroll"><table className="admin-table">
        <thead><tr><th>Created</th><th>Kind</th><th>Ref</th><th>To</th><th>Subject</th><th>Status</th><th>Tries</th><th>Last error</th></tr></thead>
        <tbody>
          {m.messages.map((x) => (
            <tr key={x.id}><td>{when(x.createdUtc)}</td><td>{x.kind}</td><td>{x.relatedReference}</td><td>{x.to}</td><td>{x.subject}</td><td>{x.status}{x.deliveredVia ? ` (${x.deliveredVia})` : ''}</td><td>{x.attempts}</td><td>{x.lastError}</td></tr>
          ))}
        </tbody>
      </table></div>
      <p className="muted">Recent applications: {m.applications.length ? m.applications.map((a) => `${a.reference} (${a.fullName})`).join(', ') : 'none'}. Recent enquiries: {m.enquiries.length}.</p>
    </section>
  )
}

function NearbyPanel() {
  const [s, setS] = useState<NearbyAdminStatus>()
  const [msg, setMsg] = useState('')
  const [busy, setBusy] = useState(false)
  const load = async () => { try { setS(await api.nearbyStatus()) } catch (e) { setMsg((e as Error).message) } }
  useEffect(() => { load() }, [])
  useEffect(() => {
    if (!s?.running) return
    const t = setTimeout(load, 5000)
    return () => clearTimeout(t)
  }, [s])
  async function run(force: boolean) {
    setBusy(true); setMsg('')
    try { await api.nearbyEnrich(force); setMsg(force ? 'Full refresh started.' : 'Enrichment started.') } catch (e) { setMsg((e as Error).message) } finally { setBusy(false); load() }
  }
  if (!s) return msg ? <p className="form-error">{msg}</p> : null
  const last = s.lastPass
  return (
    <section className="admin-nearby">
      <h2>What&rsquo;s around</h2>
      <p><strong>{s.enriched}</strong> listings enriched · <strong>{s.pending}</strong> pending · <strong className={s.failed ? 'form-error' : undefined}>{s.failed}</strong> failed · {s.noCoordinates} without coordinates · {s.places} places cached{s.running ? ' · running…' : ''}</p>
      {last && <p className="muted">Last pass: {when(last.startedUtc)}, {last.listings} listing(s), {last.cellsFetched} area(s) fetched, {last.cellsFailed} failed.{last.message ? ` ${last.message}` : ''}</p>}
      <div className="admin-bar">
        <button className="btn btn-primary" type="button" disabled={busy || s.running} onClick={() => run(false)}>Run enrichment</button>
        <button className="btn btn-ghost dark" type="button" disabled={busy || s.running} onClick={() => run(true)} title="Refetch every area, not only missing or stale ones">Re-run all</button>
      </div>
      {msg && <p className="form-ok" role="status">{msg}</p>}
    </section>
  )
}

export function Admin() {
  const { ready, isAdmin, isStaff, bumpData } = useAuth()
  const [status, setStatus] = useState<SyncStatus>()
  const [lastRun, setLastRun] = useState<SyncRun>()
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function refresh() {
    setError('')
    try { setStatus(await api.syncStatus()) } catch (e) { setError((e as Error).message) }
  }

  useEffect(() => { if (isAdmin) refresh() }, [isAdmin])

  if (!ready) return null
  if (!isAdmin) return <Navigate to={isStaff ? '/' : '/staff-login'} replace />

  async function sync(force: boolean) {
    setBusy(true); setError('')
    try { const r = await api.syncNow(force); setLastRun(r); if (r.success) bumpData(); await refresh() } catch (e) { setError((e as Error).message) } finally { setBusy(false) }
  }

  return (
    <>
    <PageHero still eyebrow="Admin" title="Feed sync" variant={1} />
    <div className="admin-page">
      <p className="muted">Pulls the Agentbox export from the configured feed source (SFTP or local folder). The server also syncs automatically on a timer.</p>
      <div className="admin-bar">
        <button className="btn btn-ghost dark" type="button" onClick={() => refresh()}>Refresh status</button>
        <button className="btn btn-primary" type="button" disabled={busy} onClick={() => sync(false)}>{busy ? 'Syncing…' : 'Sync now'}</button>
        <button className="btn btn-ghost dark" type="button" disabled={busy} onClick={() => sync(true)} title="Reprocess every file even if unchanged">Force re-sync</button>
      </div>
      {error && <p className="form-error" role="alert">{error}</p>}
      {lastRun && <p className="form-ok">Last manual run: {lastRun.success ? 'OK' : 'Failed'} – {lastRun.filesProcessed} file(s), {lastRun.listingsUpserted} listing(s). {lastRun.message}</p>}
      {status && (
        <>
          <p><strong>{status.currentListings}</strong> current listings ({status.listings} total){status.running ? ' · sync running…' : ''}
            {status.imagesMissing > 0 ? <> · <strong className="form-error">{status.imagesMissing} image(s) missing</strong> (retrying)</> : ' · no images missing'}</p>
          <div className="table-scroll"><table className="admin-table">
            <thead><tr><th>Started</th><th>Trigger</th><th>Source</th><th>Result</th><th>Found</th><th>Processed</th><th>Failed</th><th>Listings</th><th>Older ignored</th><th>Too new</th><th>Images</th><th>Missing</th><th>Message</th></tr></thead>
            <tbody>
              {status.recentRuns.map((r) => (
                <tr key={r.id}>
                  <td>{when(r.startedUtc)}</td><td>{r.trigger}</td><td>{r.source}</td><td>{r.success ? 'OK' : 'Failed'}</td>
                  <td>{r.filesFound}</td><td>{r.filesProcessed}</td><td>{r.filesFailed}</td><td>{r.listingsUpserted}</td>
                  <td>{r.listingsSkippedStale}</td><td>{r.filesTooNew}</td><td>{r.imagesStored}</td><td>{r.imagesMissing}</td><td>{r.message}</td>
                </tr>
              ))}
            </tbody>
          </table></div>
        </>
      )}
      <NearbyPanel />
      <MailPanel />
    </div>
    </>
  )
}
