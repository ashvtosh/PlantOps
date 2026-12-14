export type SessionUser = { id: string; email: string; displayName: string; roles: string[] }

export class ApiError extends Error {
  readonly status: number
  constructor(status: number, message: string) { super(message); this.status = status }
}

// Auth cookies stay HttpOnly; the browser attaches them to same-origin requests.
// Fetch a token for the current identity before every state-changing request.
export async function apiRequest<T>(path: string, options: RequestInit = {}): Promise<T> {
  const headers = new Headers(options.headers)
  const method = (options.method ?? 'GET').toUpperCase()
  const signal = options.signal ?? AbortSignal.timeout(15000)
  if (options.body) headers.set('Content-Type', 'application/json')
  if (!['GET', 'HEAD', 'OPTIONS'].includes(method)) {
    const csrf = await fetch('/api/auth/csrf', { credentials: 'same-origin', cache: 'no-store', signal })
    if (!csrf.ok) throw new ApiError(csrf.status, 'Unable to prepare the request. Please try again.')
    const data: { token: string } = await csrf.json()
    headers.set('X-CSRF-TOKEN', data.token)
  }
  const response = await fetch(path, { ...options, headers, signal, credentials: 'same-origin', cache: 'no-store' })
  if (!response.ok) {
    let workflowMessage: string | undefined
    if (response.status === 400 || response.status === 409) {
      const problem: { detail?: string; message?: string; title?: string } | null = await response.clone().json().catch(() => null)
      const candidate = problem?.detail ?? problem?.message ?? problem?.title
      if (typeof candidate === 'string' && candidate.length <= 500) workflowMessage = candidate
    }
    const message = response.status === 401
      ? path === '/api/auth/login' ? 'Sign-in failed. Check your email and password. Repeated failed attempts temporarily lock the account.' : 'Your session expired. Please sign in again.'
      : response.status === 403 ? 'Your account does not have permission for this action.'
      : response.status === 409 ? 'The record changed or the action conflicts with its current state. Refresh and try again.'
      : response.status === 429 ? 'Too many attempts. Please wait a minute and try again.'
      : 'The request could not be completed. Please try again.'
    throw new ApiError(response.status, workflowMessage ?? message)
  }
  return response.status === 204 ? undefined as T : await response.json() as T
}
