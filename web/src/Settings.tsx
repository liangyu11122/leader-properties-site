import { useEffect, useState, type FormEvent } from 'react'
import { Navigate } from 'react-router-dom'
import { api, ApiError, type MailSettings, type MailTestResult } from './api'
import { useAuth } from './AuthContext'
import { MAIL_STATUS_CHANGED } from './StaffBar'
import { PageHero } from './PageHero'
import { MailPanel, when } from './Pages'
import { Field } from './SettingsField'
import { FeedSettingsSection } from './SettingsFeed'
import { UsersSection } from './SettingsUsers'
import { SuburbProfileSection } from './SettingsSuburbs'

interface Form {
  mode: string; host: string; port: string; security: string; username: string
  password: string; clearPassword: boolean
  fromAddress: string; fromName: string; defaultTo: string; cc: string; redirectAllTo: string; sendApplicantConfirmation: boolean; sendEnquirerConfirmation: boolean
}

const toForm = (s: MailSettings): Form => ({
  mode: s.mode, host: s.host, port: String(s.port), security: s.security, username: s.username,
  password: '', clearPassword: false,
  fromAddress: s.fromAddress, fromName: s.fromName, defaultTo: s.defaultTo, cc: s.cc ?? '', redirectAllTo: s.redirectAllTo ?? '',
  sendApplicantConfirmation: s.sendApplicantConfirmation, sendEnquirerConfirmation: s.sendEnquirerConfirmation,
})

/** Admin-only: the SMTP server and the other email settings, with a real "send test email". */
function EmailSettings() {
  const [saved, setSaved] = useState<MailSettings>()
  const [form, setForm] = useState<Form>()
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [message, setMessage] = useState('')
  const [failure, setFailure] = useState('')
  const [busy, setBusy] = useState(false)
  const [testTo, setTestTo] = useState('')
  const [testResult, setTestResult] = useState<MailTestResult>()
  const [testBusy, setTestBusy] = useState(false)
  const [outboxKey, setOutboxKey] = useState(0)

  useEffect(() => {
    api.mailSettings().then((s) => { setSaved(s); setForm(toForm(s)) }, (e) => setFailure((e as Error).message))
  }, [])

  if (!form || !saved) return failure ? <p className="form-error" role="alert">{failure}</p> : <p className="muted">Loading…</p>

  const set = <K extends keyof Form>(k: K, v: Form[K]) => setForm({ ...form, [k]: v })
  const smtp = form.mode === 'Smtp'

  async function save(e: FormEvent) {
    e.preventDefault()
    if (!form) return
    setBusy(true); setErrors({}); setFailure(''); setMessage('')
    try {
      const s = await api.saveMailSettings({
        mode: form.mode, host: form.host, port: Number(form.port) || 0, security: form.security, username: form.username,
        password: form.password === '' ? null : form.password, clearPassword: form.clearPassword,
        fromAddress: form.fromAddress, fromName: form.fromName, defaultTo: form.defaultTo, cc: form.cc, redirectAllTo: form.redirectAllTo,
        sendApplicantConfirmation: form.sendApplicantConfirmation, sendEnquirerConfirmation: form.sendEnquirerConfirmation,
      })
      setSaved(s); setForm(toForm(s)); setTestResult(undefined)
      setMessage('Saved. The next email uses these settings.')
      window.dispatchEvent(new Event(MAIL_STATUS_CHANGED))
    } catch (err) {
      setFailure((err as Error).message)
      if (err instanceof ApiError && err.fields) setErrors(err.fields)
    } finally { setBusy(false) }
  }

  async function sendTest() {
    setTestBusy(true); setTestResult(undefined); setFailure('')
    try { setTestResult(await api.sendTestEmail(testTo.trim() || undefined)) } catch (err) { setFailure((err as Error).message) } finally {
      setTestBusy(false); setOutboxKey((k) => k + 1)
      refreshDelivery()
    }
  }

  function refreshDelivery() {
    api.mailSettings().then((s) => setSaved((cur) => (cur ? { ...cur, delivery: s.delivery, warnings: s.warnings } : s)), () => { /* keep what is shown */ })
    window.dispatchEvent(new Event(MAIL_STATUS_CHANGED))
  }

  const dirty = JSON.stringify(form) !== JSON.stringify({ ...toForm(saved) })

  return (
    <section className="settings-section" id="email" aria-labelledby="email-h">
      <h2 id="email-h">Email</h2>
      <p className="muted">
        Where applications and enquiries are sent. {saved.source === 'settings'
          ? <>Saved settings are in use{saved.updatedBy ? <> (last changed by {saved.updatedBy}, {when(saved.updatedUtc)})</> : null}.</>
          : 'Showing the server configuration; saving here overrides it.'}
      </p>
      {!saved.delivery.ok && (
        <div className="mail-banner" role="alert" data-testid="mail-banner">
          <strong>Email is not reaching people right now.</strong>
          <ul>{saved.delivery.problems.map((p) => <li key={p}>{p}</li>)}</ul>
          {saved.delivery.unsent > 0 && (
            <p>{saved.delivery.unsent} message{saved.delivery.unsent === 1 ? '' : 's'} {saved.delivery.mode === 'Pickup' ? 'saved as files on the server and never sent' : 'not yet sent'}
              {saved.delivery.failed > 0 ? ` (${saved.delivery.failed} failed)` : ''}. Once SMTP works, use &ldquo;Retry failed&rdquo; in the outbox below for failed ones.</p>
          )}
        </div>
      )}
      {saved.warnings.length > 0 && (
        <ul className="settings-warnings" role="status">
          {saved.warnings.map((w) => <li key={w}>{w}</li>)}
        </ul>
      )}
      <div className="mail-routing" data-testid="mail-routing">
        <h3>Where messages go</h3>
        {saved.redirectAllTo
          ? <p><strong>Test mode is on:</strong> every email goes only to <strong>{saved.redirectAllTo}</strong>, whatever the rules below say.</p>
          : <ul>
              <li><strong>Enquiries</strong> about a listing go to that listing&rsquo;s agent; other enquiries to the default recipient{saved.defaultTo ? <> ({saved.defaultTo})</> : null}. Reply-To is the person who enquired.</li>
              <li><strong>Applications</strong> (with their documents) go to the listing&rsquo;s agent, else the default recipient. Reply-To is the applicant.</li>
              <li>The person who enquired or applied only gets a copy if the confirmation switches below are on.</li>
            </ul>}
      </div>

      <form className="settings-form" onSubmit={save} noValidate>
        <div className="settings-grid">
          <Field label="Delivery mode" error={errors.mode} hint={form.mode === 'Pickup' ? 'Pickup saves emails as files and sends nothing.' : form.mode === 'Off' ? 'Off keeps emails in the outbox without sending.' : undefined}>
            <select value={form.mode} onChange={(e) => set('mode', e.target.value)}>
              <option value="Smtp">SMTP (send for real)</option>
              <option value="Pickup">Pickup (save as files, nothing is sent)</option>
              <option value="Off">Off</option>
            </select>
          </Field>
          <Field label="SMTP server" error={errors.host}>
            <input value={form.host} onChange={(e) => set('host', e.target.value)} placeholder="smtp.example.com" autoComplete="off" disabled={!smtp && !form.host} />
          </Field>
          <Field label="Port" error={errors.port} hint="587 (STARTTLS) or 465 (SSL). Port 25 is blocked on most hosts.">
            <input inputMode="numeric" value={form.port} onChange={(e) => set('port', e.target.value)} autoComplete="off" />
          </Field>
          <Field label="Security" error={errors.security}>
            <select value={form.security} onChange={(e) => set('security', e.target.value)}>
              <option value="StartTls">STARTTLS (port 587)</option>
              <option value="SslOnConnect">SSL/TLS (port 465)</option>
              <option value="None">None (not recommended)</option>
            </select>
          </Field>
          <Field label="Username" error={errors.username}>
            <input value={form.username} onChange={(e) => set('username', e.target.value)} autoComplete="off" />
          </Field>
          <Field label="Password" error={errors.password}
            hint={form.clearPassword ? 'The saved password will be removed when you save.'
              : saved.passwordNeedsReentry ? 'The saved password can no longer be read. Enter it again.'
              : saved.passwordSet ? 'A password is saved. Leave blank to keep it.' : 'No password saved.'}>
            <input type="password" value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value, clearPassword: false })}
              autoComplete="new-password" placeholder={saved.passwordSet ? '•••••••• (saved)' : ''} />
          </Field>
        </div>
        {saved.passwordSet && !form.clearPassword && (
          <p><button type="button" className="link-button" onClick={() => setForm({ ...form, password: '', clearPassword: true })}>Remove the saved password</button></p>
        )}
        {form.clearPassword && (
          <p><button type="button" className="link-button" onClick={() => setForm({ ...form, clearPassword: false })}>Keep the saved password</button></p>
        )}

        <div className="settings-grid">
          <Field label="From name" error={errors.fromName}>
            <input value={form.fromName} onChange={(e) => set('fromName', e.target.value)} />
          </Field>
          <Field label="From address" error={errors.fromAddress} hint="Most providers only accept their own domain or the login address.">
            <input type="email" value={form.fromAddress} onChange={(e) => set('fromAddress', e.target.value)} />
          </Field>
          <Field label="Default recipient" error={errors.defaultTo} hint="Applications and general enquiries arrive here. Separate several with ; or ,">
            <input value={form.defaultTo} onChange={(e) => set('defaultTo', e.target.value)} />
          </Field>
          <Field label="Cc (optional)" error={errors.cc}>
            <input value={form.cc} onChange={(e) => set('cc', e.target.value)} />
          </Field>
          <Field label="Test mode: send everything to" error={errors.redirectAllTo} hint="While filled in, every email goes only to this address, marked [TEST]. Leave empty to go live.">
            <input value={form.redirectAllTo} onChange={(e) => set('redirectAllTo', e.target.value)} />
          </Field>
        </div>
        <label className="check-row">
          <input type="checkbox" checked={form.sendApplicantConfirmation} onChange={(e) => set('sendApplicantConfirmation', e.target.checked)} />
          Send applicants a confirmation email
        </label>
        <label className="check-row">
          <input type="checkbox" checked={form.sendEnquirerConfirmation} onChange={(e) => set('sendEnquirerConfirmation', e.target.checked)} />
          Send people who enquire a short confirmation copy
        </label>

        {failure && <p className="form-error" role="alert">{failure}</p>}
        {message && <p className="form-ok" role="status">{message}</p>}
        <div className="admin-bar">
          <button className="btn btn-primary" type="submit" disabled={busy || !dirty}>{busy ? 'Saving…' : 'Save email settings'}</button>
          {dirty && <button className="btn btn-ghost dark" type="button" onClick={() => { setForm(toForm(saved)); setErrors({}); setMessage('') }}>Discard changes</button>}
        </div>
      </form>

      <div className="settings-test">
        <h3>Send a test email</h3>
        <p className="muted">Sends one real message right now using the <strong>saved</strong> settings{dirty ? ' (save your changes first)' : ''} and shows the server&rsquo;s actual answer.</p>
        <div className="admin-bar">
          <input type="email" aria-label="Test recipient" value={testTo} onChange={(e) => setTestTo(e.target.value)}
            placeholder={saved.testRecipient ? `${saved.testRecipient} (you)` : 'Recipient address'} />
          <button className="btn btn-primary" type="button" disabled={testBusy} onClick={sendTest}>{testBusy ? 'Sending…' : 'Send test email'}</button>
        </div>
        {testResult && (testResult.ok
          ? <p className="form-ok" role="status">
              {testResult.mode === 'Pickup' ? (testResult.note ?? 'Saved as a file; not sent.') : `Sent to ${testResult.to.join(', ')}${testResult.redirected ? ' (test redirect is on)' : ''}.`}
              {testResult.detail ? ` Server said: ${testResult.detail}` : ''}
            </p>
          : <p className="form-error" role="alert">Test failed: {testResult.error}</p>)}
      </div>

      {saved.recentChanges.length > 0 && (
        <details className="settings-history">
          <summary>Recent changes</summary>
          <ul>{saved.recentChanges.map((c, i) => <li key={i}>{when(c.atUtc)} · {c.actor} · {c.action === 'mail.test' ? 'test email' : 'settings'}: {c.detail}</li>)}</ul>
        </details>
      )}

      <div key={outboxKey}><MailPanel /></div>
    </section>
  )
}

export function SettingsPage() {
  const { ready, isAdmin, isStaff } = useAuth()
  if (!ready) return null
  if (!isAdmin) return <Navigate to={isStaff ? '/' : '/staff-login'} replace />
  return (
    <>
    <PageHero still eyebrow="Admin" title="Settings" variant={1} />
    <div className="admin-page settings-page">
      <nav className="settings-nav" aria-label="Settings sections">
        <a href="#feed">Property feed</a>
        <a href="#email">Email</a>
        <a href="#users">Users</a>
        <a href="#suburbs">Suburb information</a>
      </nav>
      <FeedSettingsSection />
      <EmailSettings />
      <UsersSection />
      <SuburbProfileSection />
    </div>
    </>
  )
}
