import { useCallback, useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import { ApiError, apiRequest } from './api'
import type { SessionUser } from './api'
import Dashboard from './Dashboard'
import Alerts from './Alerts'
import Maintenance from './Maintenance'
import './App.css'

function App() {
  const [user, setUser] = useState<SessionUser | null>(null)
  const [loading, setLoading] = useState(true)
  const [busy, setBusy] = useState(false)
  const [email, setEmail] = useState('')
  const [password, setPassword] = useState('')
  const [error, setError] = useState('')
  const [page, setPage] = useState<'machines' | 'alerts' | 'maintenance'>('machines')
  const [alertMachineId, setAlertMachineId] = useState<string | undefined>()
  const [selectedAlertId, setSelectedAlertId] = useState<string | undefined>()
  const [maintenanceContext, setMaintenanceContext] = useState<{ machineId?: string; alertId?: string }>()
  const openAlerts = useCallback((machineId?: string, alertId?: string) => { setAlertMachineId(machineId); setSelectedAlertId(alertId); setPage('alerts') }, [])
  const openMaintenance = useCallback((machineId?: string, alertId?: string) => { setMaintenanceContext({ machineId, alertId }); setPage('maintenance') }, [])
  const sessionExpired = useCallback(() => { setUser(null); setError('Your session expired. Please sign in again.') }, [])

  useEffect(() => {
    const controller = new AbortController()
    const timeout = window.setTimeout(() => controller.abort(), 15000)
    let disposed = false
    void apiRequest<SessionUser>('/api/auth/me', { signal: controller.signal })
      .then((session) => { if (!disposed) setUser(session) })
      .catch((failure: unknown) => {
        if (!disposed && !(failure instanceof ApiError && failure.status === 401))
          setError('Unable to reach the application. Check that the backend and database are running.')
      })
      .finally(() => { window.clearTimeout(timeout); if (!disposed) setLoading(false) })
    return () => { disposed = true; window.clearTimeout(timeout); controller.abort() }
  }, [])

  async function signIn(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    setError(''); setBusy(true)
    try {
      const session = await apiRequest<SessionUser>('/api/auth/login', {
        method: 'POST', body: JSON.stringify({ email: email.trim(), password }),
      })
      setUser(session); setPassword(''); setPage('machines')
    } catch (failure) {
      setError(failure instanceof ApiError ? failure.message : 'Unable to reach the application. Please try again.')
    } finally { setBusy(false) }
  }

  async function signOut() {
    setError(''); setBusy(true)
    try {
      await apiRequest<void>('/api/auth/logout', { method: 'POST' })
      setUser(null)
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) { setUser(null) }
      else setError('Sign-out could not be completed. Please try again.')
    } finally { setBusy(false) }
  }

  return (
    <div className="app-shell">
      <header className="topbar">
        <a className="brand" href="/" aria-label="PlantOps home"><span className="brand-icon" aria-hidden="true">P</span>PlantOps<span className="brand-divider">/</span><span className="brand-caption">Manufacturing operations</span></a>
        <div className="header-actions"><span className="environment">Demo workspace</span>{user && <button onClick={() => void signOut()} disabled={busy}>{busy ? 'Signing out...' : 'Sign out'}</button>}</div>
      </header>
      {user && <nav className="workspace-nav" aria-label="Operations pages"><button aria-current={page === 'machines' ? 'page' : undefined} onClick={() => setPage('machines')}>Machines</button><button aria-current={page === 'alerts' ? 'page' : undefined} onClick={() => openAlerts()}>Alerts</button><button aria-current={page === 'maintenance' ? 'page' : undefined} onClick={() => openMaintenance()}>Maintenance</button></nav>}
      {loading ? <main><p role="status">Checking your session...</p></main> : !user ? (
        <main className="login-layout">
          <section className="login-intro">
            <p className="eyebrow">A CONNECTED FACTORY FLOOR</p>
            <h1>The right information.<br />The right access.</h1>
            <p className="intro">Your workspace for machine monitoring, alert response, and maintenance coordination.</p>
            <div className="login-note"><span className="note-dot" /><p>Sign in with your assigned Operator or Supervisor account.</p></div>
          </section>
          <section className="login-card" aria-labelledby="login-title">
            <span className="card-label">WELCOME TO PLANTOPS</span>
            <h2 id="login-title">Sign in to your workspace</h2>
            <p className="muted">Use the demo credentials provided with this project.</p>
            <form onSubmit={(event) => void signIn(event)}>
              <label htmlFor="email">Email address</label>
              <input id="email" type="email" autoComplete="username" maxLength={254} required value={email} onChange={(event) => setEmail(event.target.value)} placeholder="you@plantops.local" disabled={busy} />
              <label htmlFor="password">Password</label>
              <input id="password" type="password" autoComplete="current-password" maxLength={256} required value={password} onChange={(event) => setPassword(event.target.value)} disabled={busy} />
              {error && <p className="error-message" role="alert">{error}</p>}
              <button className="primary-button" disabled={busy} type="submit">{busy ? 'Signing in...' : 'Sign in'}<span aria-hidden="true"> →</span></button>
            </form>
            <p className="form-note">Access is assigned by role. Contact your project administrator if you need help signing in.</p>
          </section>
        </main>
      ) : (
        <>
          {error && <div className="workspace-error error-message" role="alert">{error}</div>}
          {page === 'machines' ? <Dashboard user={user} onSessionExpired={sessionExpired} onViewAlerts={openAlerts} /> : page === 'alerts' ? <Alerts key={`${alertMachineId ?? ''}:${selectedAlertId ?? ''}`} initialMachineId={alertMachineId} initialAlertId={selectedAlertId} supervisor={user.roles.includes('Supervisor')} onOpenMaintenance={openMaintenance} onSessionExpired={sessionExpired} /> : <Maintenance key={`${maintenanceContext?.machineId ?? ''}:${maintenanceContext?.alertId ?? ''}`} initialMachineId={maintenanceContext?.machineId} initialAlertId={maintenanceContext?.alertId} supervisor={user.roles.includes('Supervisor')} onSessionExpired={sessionExpired} onOpenAlert={openAlerts} />}
        </>
      )}
    </div>
  )
}

export default App
