import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import { api, type AuthInfo } from './api'

interface AuthCtx {
  ready: boolean
  role: 'admin' | 'agent' | 'guest'
  isAdmin: boolean
  /** Admin or agent: anyone signed in to the staff area. */
  isStaff: boolean
  /** Display name of the signed-in person. */
  username: string | null
  email: string | null
  mustChangePassword: boolean
  login: (username: string, password: string) => Promise<AuthInfo>
  logout: () => Promise<void>
  changePassword: (current: string, next: string) => Promise<void>
  setup: (body: { token: string; displayName: string; email: string; password: string }) => Promise<void>
  /** Bumps after a successful sync so pages can re-fetch their listings. */
  dataVersion: number
  bumpData: () => void
}

const Ctx = createContext<AuthCtx>(null!)
export const useAuth = () => useContext(Ctx)

export function AuthProvider({ children }: { children: ReactNode }) {
  const [auth, setAuth] = useState<AuthInfo>()
  const [dataVersion, setDataVersion] = useState(0)

  useEffect(() => {
    api.me().then(setAuth, () => setAuth({ isAuthenticated: false, role: 'guest', username: null, csrfToken: '' }))
  }, [])

  const login = useCallback(async (u: string, p: string) => { const a = await api.login(u, p); setAuth(a); return a }, [])
  const logout = useCallback(async () => { setAuth(await api.logout()) }, [])
  const changePassword = useCallback(async (c: string, n: string) => { setAuth(await api.changePassword(c, n)) }, [])
  const setup = useCallback(async (b: { token: string; displayName: string; email: string; password: string }) => { setAuth(await api.setup(b)) }, [])

  const value = useMemo<AuthCtx>(() => {
    const role = auth?.role ?? 'guest'
    return {
      ready: !!auth,
      role,
      isAdmin: role === 'admin',
      isStaff: role === 'admin' || role === 'agent',
      username: auth?.displayName ?? auth?.username ?? null,
      email: auth?.email ?? null,
      mustChangePassword: !!auth?.mustChangePassword,
      login, logout, changePassword, setup, dataVersion,
      bumpData: () => setDataVersion((v) => v + 1),
    }
  }, [auth, login, logout, changePassword, setup, dataVersion])

  return <Ctx.Provider value={value}>{children}</Ctx.Provider>
}
