import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react'
import { api, type AuthInfo } from './api'

interface AuthCtx {
  ready: boolean
  isAdmin: boolean
  username: string | null
  login: (username: string, password: string) => Promise<void>
  logout: () => Promise<void>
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

  const login = useCallback(async (u: string, p: string) => { setAuth(await api.login(u, p)) }, [])
  const logout = useCallback(async () => { setAuth(await api.logout()) }, [])

  const value = useMemo<AuthCtx>(() => ({
    ready: !!auth,
    isAdmin: auth?.role === 'admin',
    username: auth?.username ?? null,
    login, logout, dataVersion,
    bumpData: () => setDataVersion((v) => v + 1),
  }), [auth, login, logout, dataVersion])

  return <Ctx.Provider value={value}>{children}</Ctx.Provider>
}
