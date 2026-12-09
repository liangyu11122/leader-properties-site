import { Link, useNavigate } from 'react-router-dom'
import { useAuth } from './AuthContext'

/** Slim bar at the very top for signed-in staff: who is signed in, plus session controls. Not rendered for guests. */
export function StaffBar() {
  const { isStaff, isAdmin, role, username, logout } = useAuth()
  const navigate = useNavigate()
  if (!isStaff) return null

  async function signOut() {
    await logout()
    navigate('/')
  }

  return (
    <div className="staff-bar" role="region" aria-label="Staff session">
      <p className="staff-hello">
        <span>Hello <strong>{username}</strong></span>
        <span className={`role-badge role-${role}`}>{isAdmin ? 'Admin' : 'Agent'}</span>
      </p>
      <nav className="staff-actions" aria-label="Staff account">
        {isAdmin && <Link to="/admin/settings">Settings</Link>}
        <Link to="/account/password">Change password</Link>
        <button type="button" onClick={signOut}>Log out</button>
      </nav>
    </div>
  )
}
