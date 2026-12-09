import { useState } from 'react'
import { api, type SyncRun } from './api'
import { useAuth } from './AuthContext'

/** Floating admin-only control. Not rendered at all for guests (see Layout). */
export function SyncButton() {
  const { bumpData, username, logout } = useAuth()
  const [busy, setBusy] = useState(false)
  const [run, setRun] = useState<SyncRun>()
  const [error, setError] = useState('')
  const [open, setOpen] = useState(false)

  async function sync() {
    setBusy(true); setError(''); setRun(undefined); setOpen(true)
    try {
      const r = await api.syncNow(false)
      setRun(r)
      if (r.success) bumpData()
    } catch (e) {
      setError((e as Error).message)
    } finally {
      setBusy(false)
    }
  }

  return (
    <div className="admin-fab" role="region" aria-label="Admin tools">
      {open && (
        <div className="admin-fab-panel" role="status" aria-live="polite">
          <button className="admin-fab-close" type="button" aria-label="Dismiss" onClick={() => setOpen(false)}>×</button>
          {busy && <p>Syncing from the agency feed…</p>}
          {error && <p className="form-error">{error}</p>}
          {run && (
            <>
              <p className={run.success ? 'form-ok' : 'form-error'}>{run.success ? 'Sync complete' : 'Sync failed'}</p>
              <ul>
                <li>Files found: {run.filesFound}</li>
                <li>Processed: {run.filesProcessed} · Failed: {run.filesFailed}</li>
                <li>Listings updated: {run.listingsUpserted}{run.listingsSkippedStale > 0 ? ` · ${run.listingsSkippedStale} older version(s) ignored` : ''}</li>
                {run.imagesStored > 0 && <li>Images stored: {run.imagesStored}</li>}
                {run.imagesMissing > 0 && <li className="form-error">{run.imagesMissing} image(s) missing – will retry</li>}
                {run.filesTooNew > 0 && <li>{run.filesTooNew} file(s) still uploading – skipped</li>}
              </ul>
              {run.message && <p className="muted">{run.message}</p>}
              {run.success && run.filesProcessed === 0 && <p className="muted">No new or changed files since the last sync.</p>}
            </>
          )}
        </div>
      )}
      <div className="admin-fab-bar">
        <span className="admin-fab-user">Admin: {username}</span>
        <button className="btn btn-primary" type="button" disabled={busy} onClick={sync}>
          {busy ? 'Syncing…' : 'Sync now'}
        </button>
        <button className="admin-fab-link" type="button" onClick={() => logout()}>Sign out</button>
      </div>
    </div>
  )
}
