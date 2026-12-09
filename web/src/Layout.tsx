import { useEffect, useState } from 'react'
import { Link, NavLink, Navigate, Outlet, useLocation } from 'react-router-dom'
import { useApp } from './AppContext'
import { useAuth } from './AuthContext'
import { StaffBar } from './StaffBar'
import { SyncButton } from './SyncButton'

export function Layout() {
  const { pathname } = useLocation()
  const [open, setOpen] = useState(false)
  const { site } = useApp()
  const { ready, isAdmin, isStaff, mustChangePassword, dataVersion } = useAuth()

  useEffect(() => {
    setOpen(false)
    window.scrollTo({ top: 0 })
  }, [pathname])

  // A temporary password is only good for one thing: choosing a new one.
  if (mustChangePassword && pathname !== '/account/password') return <Navigate to="/account/password" replace />

  const cls = ({ isActive }: { isActive: boolean }) => (isActive ? 'is-active' : undefined)

  return (
    <>
      <StaffBar />
      <div className="site-shell">
      <header className="site-header">
        {site?.previewReadOnly && (
          <p className="preview-notice" role="note">Preview site: enquiries and applications are switched off.</p>
        )}
        <a className="skip-link" href="#main">Skip to content</a>
        <nav className="nav-shell" aria-label="Primary navigation">
          <Link className="brand" to="/" aria-label="Leader Properties home">
            <img src="/assets/logo-transparent.png" alt="Leader Properties Real Estate" />
          </Link>
          <ul id="primary-menu" className={`primary-menu${open ? ' is-open' : ''}`}>
            <li><NavLink to="/buy" className={cls}>Buy</NavLink></li>
            <li><NavLink to="/rent" className={cls}>Rent</NavLink></li>
            <li><NavLink to="/sold" className={cls}>Sold</NavLink></li>
            <li><NavLink to="/agents" className={cls}>Agents</NavLink></li>
            <li><NavLink to="/contact" className={cls}>Contact</NavLink></li>
          </ul>
          <button className="menu-pill" type="button" aria-label={open ? 'Close menu' : 'Open menu'} aria-expanded={open} aria-controls="primary-menu" onClick={() => setOpen((o) => !o)}>
            <span>Menu</span>
            <span className="menu-lines" />
          </button>
        </nav>
      </header>

      <main id="main">
        <Outlet key={dataVersion} />
      </main>

      <footer className="site-footer">
        <div>
          <img src="/assets/logo-transparent.png" alt="Leader Properties Real Estate" />
          <p>{site?.name ?? 'Leader Properties'} Real Estate</p>
        </div>
        <nav aria-label="Footer">
          <Link to="/">Home</Link>
          <Link to="/privacy">Privacy / Disclaimer</Link>
          <Link to="/suburbs">Suburbs</Link>
          {ready && (isAdmin ? <Link to="/admin">Admin</Link> : !isStaff && <Link className="staff-link" to="/staff-login">Staff login</Link>)}
        </nav>
        <span>Property data synced from the agency CRM.</span>
      </footer>
      </div>
      {isStaff && <SyncButton />}
    </>
  )
}
