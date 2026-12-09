import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { api, type StaffUser } from './api'
import { useAuth } from './AuthContext'
import { when } from './Pages'
import { Field } from './SettingsField'

/** Admin-only: the people who can sign in. Temporary passwords are shown once, at creation or reset. */
export function UsersSection() {
  const { email: myEmail } = useAuth()
  const [users, setUsers] = useState<StaffUser[]>()
  const [failure, setFailure] = useState('')
  const [notice, setNotice] = useState<{ name: string; email: string; password: string } | null>(null)
  const [name, setName] = useState('')
  const [email, setEmail] = useState('')
  const [role, setRole] = useState('Agent')
  const [busy, setBusy] = useState(false)

  const load = useCallback(() => api.users().then(setUsers, (e) => setFailure((e as Error).message)), [])
  useEffect(() => { load() }, [load])

  async function create(e: FormEvent) {
    e.preventDefault()
    setBusy(true); setFailure(''); setNotice(null)
    try {
      const r = await api.createUser({ displayName: name.trim(), email: email.trim(), role })
      setNotice({ name: r.user.displayName, email: r.user.email, password: r.temporaryPassword })
      setName(''); setEmail(''); setRole('Agent')
      await load()
    } catch (err) { setFailure((err as Error).message) } finally { setBusy(false) }
  }

  async function act(fn: () => Promise<unknown>) {
    setFailure(''); setNotice(null)
    try { await fn(); await load() } catch (err) { setFailure((err as Error).message); await load() }
  }

  async function reset(u: StaffUser) {
    setFailure(''); setNotice(null)
    try {
      const r = await api.resetUserPassword(u.id)
      setNotice({ name: u.displayName, email: u.email, password: r.temporaryPassword })
      await load()
    } catch (err) { setFailure((err as Error).message) }
  }

  return (
    <section className="settings-section" id="users" aria-labelledby="users-h">
      <h2 id="users-h">Users</h2>
      <p className="muted">
        Administrators can use everything, including Settings. Agents can sign in and run &ldquo;Sync now&rdquo; but cannot open Settings.
        There must always be at least one active administrator.
      </p>

      {failure && <p className="form-error" role="alert">{failure}</p>}
      {notice && (
        <div className="settings-notice" role="status">
          <p><strong>Temporary password for {notice.name} ({notice.email}):</strong></p>
          <p><code className="temp-password" data-testid="temp-password">{notice.password}</code></p>
          <p className="muted">Shown only once. Give it to them privately; they must choose a new password when they sign in.</p>
          <button type="button" className="link-button" onClick={() => setNotice(null)}>Hide</button>
        </div>
      )}

      {!users ? <p className="muted">Loading…</p> : (
        <ul className="user-list" aria-label="Users">
          {users.map((u) => {
            const me = !!myEmail && u.email.toLowerCase() === myEmail.toLowerCase()
            return (
              <li key={u.id} className={u.isActive ? 'user-row' : 'user-row inactive'} data-testid="user-row">
                <div className="user-who">
                  <strong>{u.displayName}</strong>{me && <span className="you-tag"> (you)</span>}
                  <span className="muted">{u.email}</span>
                  <span className="muted">
                    {u.isActive ? 'Active' : 'Disabled'}{u.mustChangePassword ? ' · must change password' : ''} · {u.lastLoginUtc ? `last sign-in ${when(u.lastLoginUtc)}` : 'never signed in'}
                  </span>
                </div>
                <div className="user-actions">
                  <select value={u.role} onChange={(e) => act(() => api.updateUser(u.id, { role: e.target.value }))} aria-label={`Role for ${u.displayName}`}>
                    <option value="Admin">Admin</option>
                    <option value="Agent">Agent</option>
                  </select>
                  <button type="button" className="btn btn-ghost dark" onClick={() => reset(u)}>Reset password</button>
                  <button type="button" className="btn btn-ghost dark" onClick={() => act(() => api.updateUser(u.id, { isActive: !u.isActive }))}>
                    {u.isActive ? 'Disable' : 'Enable'}
                  </button>
                </div>
              </li>
            )
          })}
        </ul>
      )}

      <form className="settings-form" onSubmit={create} noValidate>
        <h3>Add a user</h3>
        <div className="settings-grid">
          <Field label="Name"><input value={name} onChange={(e) => setName(e.target.value)} autoComplete="off" /></Field>
          <Field label="Email (their sign-in)"><input type="email" value={email} onChange={(e) => setEmail(e.target.value)} autoComplete="off" /></Field>
          <Field label="Role">
            <select value={role} onChange={(e) => setRole(e.target.value)}>
              <option value="Agent">Agent</option>
              <option value="Admin">Admin</option>
            </select>
          </Field>
        </div>
        <div className="admin-bar">
          <button className="btn btn-primary" type="submit" disabled={busy || !name.trim() || !email.trim()}>{busy ? 'Adding…' : 'Add user'}</button>
        </div>
      </form>
    </section>
  )
}
