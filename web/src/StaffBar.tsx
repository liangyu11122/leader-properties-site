import { useEffect, useState } from 'react'
import { Link, useLocation, useNavigate } from 'react-router-dom'
import { api } from './api'
import { useAuth } from './AuthContext'

/** Settings > Email dispatches this after saving or sending a test so the warning marker updates without a reload. */
export const MAIL_STATUS_CHANGED = 'mail-status-changed'

/** Slim bar at the very top for signed-in staff: Settings (Admin) on the left; who is signed in and Log out on the right. Not rendered for guests. */
export function StaffBar() {
  const { isStaff, isAdmin, role, username, logout } = useAuth()
  const navigate = useNavigate()
  const location = useLocation()
  const [mailProblem, setMailProblem] = useState('')

  useEffect(() => {
    if (!isAdmin) { setMailProblem(''); return }
    let live = true
    const load = () => api.mailDelivery().then(
      (d) => { if (live) setMailProblem(d.ok ? '' : d.problems[0] ?? 'Email is not being delivered.') },
      () => { /* the marker is a hint only */ })
    load()
    window.addEventListener(MAIL_STATUS_CHANGED, load)
    return () => { live = false; window.removeEventListener(MAIL_STATUS_CHANGED, load) }
  }, [isAdmin, location.pathname])

  if (!isStaff) return null

  async function signOut() {
    await logout()
    navigate('/')
  }

  return (
    <div className="staff-bar" role="region" aria-label="Staff session">
      <nav className="staff-left" aria-label="Staff tools">
        {isAdmin && (
          <Link to="/admin/settings" title={mailProblem || undefined} aria-label={mailProblem ? 'Settings (email is not being delivered)' : undefined}>
            Settings
            {mailProblem && <span className="staff-warn" data-testid="mail-warning" aria-hidden="true">!</span>}
          </Link>
        )}
      </nav>
      <div className="staff-right">
        <p className="staff-hello">
          <span>Hello <strong>{username}</strong></span>
          <span className={`role-badge role-${role}`}>{isAdmin ? 'Admin' : 'Agent'}</span>
        </p>
        <button type="button" className="staff-logout" onClick={signOut}>Log out</button>
      </div>
    </div>
  )
}
