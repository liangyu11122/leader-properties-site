import type { ReactNode } from 'react'

export function Field({ label, error, hint, children }: { label: string; error?: string; hint?: string; children: ReactNode }) {
  return (
    <label className={error ? 'has-error' : undefined}>
      {label}
      {children}
      {hint && <span className="hint">{hint}</span>}
      {error && <span className="form-error" role="alert">{error}</span>}
    </label>
  )
}
