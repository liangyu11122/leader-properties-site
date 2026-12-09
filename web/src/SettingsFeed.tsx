import { useEffect, useState, type FormEvent } from 'react'
import { api, ApiError, type FeedSettings, type FeedSettingsInput, type FeedTestResult } from './api'
import { when } from './Pages'
import { Field } from './SettingsField'

interface Form { source: string; host: string; port: string; username: string; remotePath: string; intervalMinutes: string; password: string; clearPassword: boolean }

const toForm = (s: FeedSettings): Form => ({
  source: s.source, host: s.host, port: String(s.port), username: s.username, remotePath: s.remotePath,
  intervalMinutes: String(s.intervalMinutes), password: '', clearPassword: false,
})

const toInput = (f: Form): FeedSettingsInput => ({
  source: f.source, host: f.host, port: Number(f.port) || 0, username: f.username, remotePath: f.remotePath,
  intervalMinutes: Number(f.intervalMinutes) || 0, password: f.password === '' ? null : f.password, clearPassword: f.clearPassword,
})

/** Admin-only: where the property listings come from, with a read-only connection test and a "Sync now" button. */
export function FeedSettingsSection() {
  const [saved, setSaved] = useState<FeedSettings>()
  const [form, setForm] = useState<Form>()
  const [errors, setErrors] = useState<Record<string, string>>({})
  const [message, setMessage] = useState('')
  const [failure, setFailure] = useState('')
  const [busy, setBusy] = useState(false)
  const [test, setTest] = useState<FeedTestResult>()
  const [testBusy, setTestBusy] = useState(false)
  const [syncBusy, setSyncBusy] = useState(false)
  const [syncNote, setSyncNote] = useState('')

  useEffect(() => {
    api.feedSettings().then((s) => { setSaved(s); setForm(toForm(s)) }, (e) => setFailure((e as Error).message))
  }, [])

  if (!form || !saved) return <section className="settings-section" id="feed">{failure ? <p className="form-error" role="alert">{failure}</p> : <p className="muted">Loading…</p>}</section>

  const set = <K extends keyof Form>(k: K, v: Form[K]) => setForm({ ...form, [k]: v })
  const sftp = form.source === 'Sftp'
  const dirty = JSON.stringify(form) !== JSON.stringify(toForm(saved))

  async function save(e: FormEvent) {
    e.preventDefault()
    if (!form) return
    setBusy(true); setErrors({}); setFailure(''); setMessage('')
    try {
      const s = await api.saveFeedSettings(toInput(form))
      setSaved(s); setForm(toForm(s)); setTest(undefined)
      setMessage('Saved. The next sync uses these settings and starts right away.')
    } catch (err) {
      setFailure((err as Error).message)
      if (err instanceof ApiError && err.fields) setErrors(err.fields)
    } finally { setBusy(false) }
  }

  async function runTest() {
    if (!form) return
    setTestBusy(true); setTest(undefined); setFailure(''); setErrors({})
    try { setTest(await api.testFeed(toInput(form))) } catch (err) {
      setFailure((err as Error).message)
      if (err instanceof ApiError && err.fields) setErrors(err.fields)
    } finally { setTestBusy(false) }
  }

  async function syncNow() {
    setSyncBusy(true); setSyncNote('')
    try {
      const run = await api.syncNow(false)
      setSyncNote(run.success ? `Sync finished: ${run.listingsUpserted} listing(s) updated.` : `Sync failed: ${run.message ?? 'see the log'}`)
      setSaved(await api.feedSettings())
    } catch (err) { setSyncNote((err as Error).message) } finally { setSyncBusy(false) }
  }

  const last = saved.lastRun

  return (
    <section className="settings-section" id="feed" aria-labelledby="feed-h">
      <h2 id="feed-h">Property feed</h2>
      <p className="muted">
        Where the listings come from. {saved.origin === 'settings'
          ? <>Saved settings are in use{saved.updatedBy ? <> (last changed by {saved.updatedBy}, {when(saved.updatedUtc)})</> : null}.</>
          : 'Showing the server configuration; saving here overrides it.'}
      </p>
      {saved.warnings.length > 0 && (
        <ul className="settings-warnings" role="status">
          {saved.warnings.map((w) => <li key={w}>{w}</li>)}
        </ul>
      )}

      <div className="settings-summary">
        <p><strong>{saved.listings}</strong> listing{saved.listings === 1 ? '' : 's'} on the site.</p>
        <p className="muted">
          {last ? <>Last sync {when(last.finishedUtc ?? last.startedUtc)}: {last.success ? 'OK' : 'failed'} ({last.source}, {last.filesProcessed}/{last.filesFound} file(s){last.message ? `, ${last.message}` : ''}).</> : 'No sync has run yet.'}
        </p>
        <div className="admin-bar">
          <button className="btn btn-primary" type="button" onClick={syncNow} disabled={syncBusy || saved.running}>{syncBusy || saved.running ? 'Syncing…' : 'Sync now'}</button>
        </div>
        {syncNote && <p role="status" className={syncNote.startsWith('Sync finished') ? 'form-ok' : 'form-error'}>{syncNote}</p>}
      </div>

      <form className="settings-form" onSubmit={save} noValidate>
        <div className="settings-grid">
          <Field label="Source" error={errors.source} hint={form.source === 'Local' ? 'Local reads sample files from a folder on the server. Use SFTP for the agency\u2019s live feed.' : undefined}>
            <select value={form.source} onChange={(e) => set('source', e.target.value)}>
              <option value="Sftp">SFTP (the agency&rsquo;s feed server)</option>
              <option value="Local">Local folder (sample files)</option>
            </select>
          </Field>
          <Field label="SFTP host" error={errors.host}>
            <input value={form.host} onChange={(e) => set('host', e.target.value)} placeholder="ftp.example.com" autoComplete="off" />
          </Field>
          <Field label="Port" error={errors.port}>
            <input inputMode="numeric" value={form.port} onChange={(e) => set('port', e.target.value)} autoComplete="off" />
          </Field>
          <Field label="Username" error={errors.username}>
            <input value={form.username} onChange={(e) => set('username', e.target.value)} autoComplete="off" />
          </Field>
          <Field label="Password" error={errors.password}
            hint={form.clearPassword ? 'The saved password will be removed when you save.'
              : saved.passwordNeedsReentry ? 'The saved password can no longer be read. Enter it again.'
              : saved.passwordSet ? 'A password is set. Leave blank to keep it.' : 'No password set.'}>
            <input type="password" value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value, clearPassword: false })}
              autoComplete="new-password" placeholder={saved.passwordSet ? '•••••••• (set)' : ''} />
          </Field>
          <Field label="Folder on the server" error={errors.remotePath} hint="For example /www/in">
            <input value={form.remotePath} onChange={(e) => set('remotePath', e.target.value)} autoComplete="off" />
          </Field>
          <Field label="Check every (minutes)" error={errors.intervalMinutes} hint="Saving also runs a sync straight away.">
            <input inputMode="numeric" value={form.intervalMinutes} onChange={(e) => set('intervalMinutes', e.target.value)} autoComplete="off" />
          </Field>
        </div>
        {saved.passwordSet && !form.clearPassword && (
          <p><button type="button" className="link-button" onClick={() => setForm({ ...form, password: '', clearPassword: true })}>Remove the saved password</button></p>
        )}
        {form.clearPassword && (
          <p><button type="button" className="link-button" onClick={() => setForm({ ...form, clearPassword: false })}>Keep the saved password</button></p>
        )}
        <p className="muted">
          The site only ever reads from the server; it never uploads or deletes there{saved.deleteRemoteAfterProcessing ? ' (deleting after processing is switched on in the server configuration)' : ''}.
          {!sftp && <> Local folder: {saved.localFolder.path} ({saved.localFolder.exists ? `${saved.localFolder.files} file(s)` : 'missing'}).</>}
        </p>

        {failure && <p className="form-error" role="alert">{failure}</p>}
        {message && <p className="form-ok" role="status">{message}</p>}
        <div className="admin-bar">
          <button className="btn btn-primary" type="submit" disabled={busy || !dirty}>{busy ? 'Saving…' : 'Save feed settings'}</button>
          <button className="btn btn-ghost dark" type="button" onClick={runTest} disabled={testBusy}>{testBusy ? 'Testing…' : 'Test connection'}</button>
          {dirty && <button className="btn btn-ghost dark" type="button" onClick={() => { setForm(toForm(saved)); setErrors({}); setMessage('') }}>Discard changes</button>}
        </div>
      </form>

      {test && (test.ok
        ? <div className="form-ok" role="status">
            <p>Connected. {test.source === 'Sftp' ? 'The folder' : 'The local folder'} has {test.files} file(s), {test.feedFiles} of them listing files.</p>
            {test.sample.length > 0 && <p className="muted">Newest: {test.sample.join(', ')}</p>}
          </div>
        : <p className="form-error" role="alert">Connection failed: {test.error}</p>)}

      {saved.recentChanges.length > 0 && (
        <details className="settings-history">
          <summary>Recent changes</summary>
          <ul>{saved.recentChanges.map((c, i) => <li key={i}>{when(c.atUtc)} · {c.actor} · {c.action === 'feed.test' ? 'connection test' : 'settings'}: {c.detail}</li>)}</ul>
        </details>
      )}
    </section>
  )
}
