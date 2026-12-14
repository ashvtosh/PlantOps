import { useEffect, useState } from 'react'
import { ApiError, apiRequest } from './api'
import './Maintenance.css'

export type MaintenanceRecord = { id: string; machineId: string; machineCode: string; machineName: string; alertId: string | null; title: string; description: string; status: string; createdByName: string; createdAtUtc: string; startedByName: string | null; startedAtUtc: string | null; completedByName: string | null; completedAtUtc: string | null; completionNotes: string | null; rowVersion: string }
type Machine = { id: string; code: string; name: string }
type AlertOption = { id: string; machineName: string; metric: string; raisedAtUtc: string }
type WorkList = { items: MaintenanceRecord[]; total: number; limit: number; offset: number }
type Props = { supervisor: boolean; initialMachineId?: string; initialAlertId?: string; onSessionExpired: () => void; onOpenAlert: (machineId?: string, alertId?: string) => void }
const dateTime = (value: string) => new Date(value).toLocaleString([], { dateStyle: 'medium', timeStyle: 'medium' })
const statusLabel = (value: string) => value === 'InProgress' ? 'In progress' : value

export default function Maintenance({ supervisor, initialMachineId, initialAlertId, onSessionExpired, onOpenAlert }: Props) {
  const [machines, setMachines] = useState<Machine[]>([])
  const [machineFilter, setMachineFilter] = useState(initialMachineId ?? '')
  const [alertFilter, setAlertFilter] = useState(initialAlertId ?? '')
  const [status, setStatus] = useState('All')
  const [offset, setOffset] = useState(0)
  const [snapshot, setSnapshot] = useState<{ data: WorkList; at: string } | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [detailSnapshot, setDetailSnapshot] = useState<{ id: string; record: MaintenanceRecord | null; error: string } | null>(null)
  const [error, setError] = useState('')
  const [refresh, setRefresh] = useState(0)
  const [createMachine, setCreateMachine] = useState(initialMachineId ?? '')
  const [createAlert, setCreateAlert] = useState(initialAlertId ?? '')
  const [alertOptions, setAlertOptions] = useState<{ machineId: string; items: AlertOption[] } | null>(null)
  const [title, setTitle] = useState('')
  const [description, setDescription] = useState('')
  const [creating, setCreating] = useState(false)
  const [createError, setCreateError] = useState('')
  const [busy, setBusy] = useState(false)
  const [notesDraft, setNotesDraft] = useState<{ id: string; value: string } | null>(null)
  const [feedback, setFeedback] = useState<{ id: string; message: string; error: boolean } | null>(null)
  const data = snapshot?.data
  const detail = detailSnapshot?.id === selectedId ? detailSnapshot?.record : null
  const detailError = detailSnapshot?.id === selectedId ? detailSnapshot?.error : ''
  const notes = notesDraft?.id === selectedId ? notesDraft?.value ?? '' : ''
  const currentFeedback = feedback?.id === selectedId ? feedback : null

  useEffect(() => {
    const controller = new AbortController()
    void apiRequest<Machine[]>('/api/machines', { signal: controller.signal }).then(setMachines)
      .catch((failure: unknown) => { if (!controller.signal.aborted && failure instanceof ApiError && failure.status === 401) onSessionExpired() })
    return () => controller.abort()
  }, [onSessionExpired])

  useEffect(() => {
    if (!createMachine || !supervisor) return
    const controller = new AbortController()
    void apiRequest<{ items: AlertOption[] }>(`/api/alerts?status=Open&machineId=${createMachine}&limit=100`, { signal: controller.signal })
      .then(result => { if (!controller.signal.aborted) setAlertOptions({ machineId: createMachine, items: result.items }) })
      .catch((failure: unknown) => { if (!controller.signal.aborted && failure instanceof ApiError && failure.status === 401) onSessionExpired() })
    return () => controller.abort()
  }, [createMachine, supervisor, refresh, onSessionExpired])

  useEffect(() => {
    const controller = new AbortController()
    let disposed = false
    let timer: ReturnType<typeof setTimeout>
    async function load() {
      const query = new URLSearchParams({ limit: '25', offset: String(offset) })
      if (status !== 'All') query.set('status', status)
      if (machineFilter) query.set('machineId', machineFilter)
      if (alertFilter) query.set('alertId', alertFilter)
      try {
        const result = await apiRequest<WorkList>(`/api/maintenance?${query}`, { signal: AbortSignal.any([controller.signal, AbortSignal.timeout(12000)]) })
        if (!disposed) { setSnapshot({ data: result, at: new Date().toISOString() }); setSelectedId(previous => previous ?? result.items[0]?.id ?? null); setError('') }
      } catch (failure) {
        if (!disposed) {
          if (failure instanceof ApiError && failure.status === 401) onSessionExpired()
          else setError('Maintenance records could not be refreshed. Any records shown are from the last successful update.')
        }
      } finally { if (!disposed) timer = setTimeout(() => void load(), 5000) }
    }
    void load()
    return () => { disposed = true; clearTimeout(timer); controller.abort() }
  }, [machineFilter, alertFilter, status, offset, refresh, onSessionExpired])

  useEffect(() => {
    if (!selectedId) return
    const controller = new AbortController()
    void apiRequest<MaintenanceRecord>(`/api/maintenance/${selectedId}`, { signal: AbortSignal.any([controller.signal, AbortSignal.timeout(12000)]) })
      .then(record => { if (!controller.signal.aborted) setDetailSnapshot({ id: selectedId, record, error: '' }) })
      .catch((failure: unknown) => { if (!controller.signal.aborted) { if (failure instanceof ApiError && failure.status === 401) onSessionExpired(); else setDetailSnapshot({ id: selectedId, record: null, error: 'Unable to load this maintenance record.' }) } })
    return () => controller.abort()
  }, [selectedId, snapshot?.at, onSessionExpired])

  function resetList() { setOffset(0); setSelectedId(null); setSnapshot(null); setFeedback(null) }

  async function createWork() {
    setCreating(true); setCreateError('')
    try {
      const record = await apiRequest<MaintenanceRecord>('/api/maintenance', { method: 'POST', body: JSON.stringify({ machineId: createMachine, alertId: createAlert || null, title, description }) })
      setSelectedId(record.id); setDetailSnapshot({ id: record.id, record, error: '' }); setTitle(''); setDescription('')
      setFeedback({ id: record.id, message: 'Maintenance work created.', error: false }); setRefresh(value => value + 1)
    } catch (failure) { if (failure instanceof ApiError && failure.status === 401) onSessionExpired(); setCreateError(failure instanceof ApiError ? failure.message : 'Unable to create maintenance work.') }
    finally { setCreating(false) }
  }

  async function transition(action: 'start' | 'complete') {
    if (!detail) return
    const id = detail.id
    setBusy(true); setFeedback(null)
    try {
      await apiRequest<void>(`/api/maintenance/${id}/${action}`, { method: 'POST', body: JSON.stringify({ rowVersion: detail.rowVersion, ...(action === 'complete' ? { notes } : {}) }) })
      const record = await apiRequest<MaintenanceRecord>(`/api/maintenance/${id}`)
      setDetailSnapshot({ id, record, error: '' }); setNotesDraft(null)
      setFeedback({ id, message: action === 'start' ? 'Work started. The machine is now under maintenance.' : 'Work completed. Restore normal simulated operation from Machines when all work is finished.', error: false })
      setRefresh(value => value + 1)
    } catch (failure) { if (failure instanceof ApiError && failure.status === 401) onSessionExpired(); setFeedback({ id, message: failure instanceof ApiError ? failure.message : 'The work update failed. Refresh and retry.', error: true }); setRefresh(value => value + 1) }
    finally { setBusy(false) }
  }

  return <main className="dashboard-layout">
    <div className="dashboard-heading"><div><p className="eyebrow">PLANT HEALTH / MAINTENANCE</p><h1>Maintenance work</h1><p className="dashboard-subtitle">Track the work required to return machines to normal operation.</p></div><div className="dashboard-meta"><span>{supervisor ? 'Supervisor controls' : 'Operator / view only'}</span><button onClick={() => setRefresh(value => value + 1)}>Refresh work</button></div></div>
    {error && <p className="error-message" role="alert">{error}</p>}
    {alertFilter && <div className="demo-banner"><span>Showing work linked to the selected alert.</span><button onClick={() => { setAlertFilter(''); setMachineFilter(''); resetList() }}>Show all work</button></div>}
    {supervisor && <section className="maintenance-create" aria-labelledby="create-work-title"><div><p className="eyebrow">PLAN THE WORK</p><h2 id="create-work-title">Create maintenance record</h2><p>Link the record to an alert when the work addresses that incident.</p></div><form onSubmit={event => { event.preventDefault(); void createWork() }}><div className="work-form-grid"><div><label htmlFor="work-machine">Machine</label><select id="work-machine" required value={createMachine} disabled={creating} onChange={event => { setCreateMachine(event.target.value); setCreateAlert('') }}><option value="">Select a machine</option>{machines.map(machine => <option key={machine.id} value={machine.id}>{machine.code} / {machine.name}</option>)}</select></div><div><label htmlFor="work-alert">Linked alert (optional)</label><select id="work-alert" value={createAlert} disabled={creating || !createMachine} onChange={event => setCreateAlert(event.target.value)}><option value="">No linked alert</option>{alertOptions?.machineId === createMachine && alertOptions.items.map(alert => <option key={alert.id} value={alert.id}>{alert.metric} / {dateTime(alert.raisedAtUtc)}</option>)}</select></div><div><label htmlFor="work-title">Title</label><input id="work-title" required minLength={3} maxLength={160} value={title} disabled={creating} onChange={event => setTitle(event.target.value)} placeholder="Inspect cooling fan" /></div><div><label htmlFor="work-description">Work description</label><textarea id="work-description" required minLength={5} maxLength={2000} value={description} disabled={creating} onChange={event => setDescription(event.target.value)} placeholder="Describe the issue and planned work." /></div></div>{createError && <p className="error-message" role="alert">{createError}</p>}<button className="primary-button" disabled={creating || !createMachine}>{creating ? 'Creating...' : 'Create work record'}</button></form></section>}
    <div className="alert-filter-bar"><div><label htmlFor="work-filter-machine">Machine</label><select id="work-filter-machine" value={machineFilter} onChange={event => { setMachineFilter(event.target.value); setAlertFilter(''); resetList() }}><option value="">All machines</option>{machines.map(machine => <option key={machine.id} value={machine.id}>{machine.code} / {machine.name}</option>)}</select></div><div><label htmlFor="work-filter-status">Status</label><select id="work-filter-status" value={status} onChange={event => { setStatus(event.target.value); resetList() }}><option value="All">All statuses</option><option value="Open">Open</option><option value="InProgress">In progress</option><option value="Completed">Completed</option></select></div></div>
    <section className="alert-grid"><div className="alert-list-panel"><div className="alert-panel-heading"><h2>Work records</h2><span>{data ? `${data.total} matching` : 'Loading...'}</span></div>{!data ? <p className="alert-empty" role="status">Loading maintenance records...</p> : <><div className="alert-list">{data.items.map(record => <button key={record.id} className={`alert-list-item ${selectedId === record.id ? 'alert-selected' : ''}`} aria-pressed={selectedId === record.id} onClick={() => { setSelectedId(record.id); setFeedback(null) }}><span className="alert-item-top"><strong>{record.title}</strong><span className={`work-status work-${record.status.toLowerCase()}`}>{statusLabel(record.status)}</span></span><span className="alert-item-message">{record.machineCode} / {record.machineName}</span><span className="alert-item-bottom">Created {dateTime(record.createdAtUtc)}{record.alertId ? ' · Linked to an alert' : ''}</span></button>)}</div>{data.items.length === 0 && <div className="alert-empty"><strong>No matching work records</strong><p>{supervisor ? 'Create a record above or change the filters.' : 'A Supervisor can create and update maintenance work.'}</p></div>}<div className="alert-pagination"><span>{data.items.length ? `${offset + 1}–${offset + data.items.length} of ${data.total}` : '0 results'}</span><div><button disabled={offset === 0} onClick={() => { setOffset(Math.max(0, offset - 25)); setSelectedId(null) }}>Previous</button><button disabled={offset + data.limit >= data.total} onClick={() => { setOffset(offset + 25); setSelectedId(null) }}>Next</button></div></div></>}</div>
      <article className="alert-detail-panel">{!selectedId ? <div className="alert-empty"><h2>Select a work record</h2><p>Review its description, progress, and audit history here.</p></div> : detailError ? <p className="error-message" role="alert">{detailError}</p> : !detail ? <p className="alert-empty" role="status">Loading work details...</p> : <><p className="eyebrow">{detail.machineCode} / WORK RECORD</p><div className="alert-detail-heading"><h2>{detail.title}</h2><span className={`work-status work-${detail.status.toLowerCase()}`}>{statusLabel(detail.status)}</span></div><p className="maintenance-description">{detail.description}</p><p className="muted">{detail.machineName}</p>{detail.alertId && <button onClick={() => onOpenAlert(detail.machineId, detail.alertId ?? undefined)}>Review linked alert</button>}<h3 className="alert-section-title">Work history</h3><ol className="alert-timeline"><li><strong>Created by {detail.createdByName}</strong><span>{dateTime(detail.createdAtUtc)}</span></li>{detail.startedAtUtc && <li><strong>Started by {detail.startedByName || 'a recorded user'}</strong><span>{dateTime(detail.startedAtUtc)}</span><p>Machine placed under maintenance.</p></li>}{detail.completedAtUtc && <li><strong>Completed by {detail.completedByName || 'a recorded user'}</strong><span>{dateTime(detail.completedAtUtc)}</span><p className="preserve-lines">{detail.completionNotes}</p></li>}</ol>{currentFeedback && <p className={currentFeedback.error ? 'error-message' : 'success-message'} role={currentFeedback.error ? 'alert' : 'status'}>{currentFeedback.message}</p>}{supervisor && detail.status === 'Open' && <div className="acknowledge-action"><p>Starting work places the machine under maintenance and pauses normal simulated operation.</p><button className="primary-button" disabled={busy} onClick={() => void transition('start')}>{busy ? 'Starting...' : 'Start maintenance'}</button></div>}{supervisor && detail.status === 'InProgress' && <form className="work-complete-form" onSubmit={event => { event.preventDefault(); void transition('complete') }}><label htmlFor="completion-notes">Completion notes</label><textarea id="completion-notes" required minLength={5} maxLength={2000} value={notes} onChange={event => setNotesDraft({ id: detail.id, value: event.target.value })} disabled={busy} placeholder="Describe the work performed and checks completed." /><button className="primary-button" disabled={busy}>{busy ? 'Completing...' : 'Complete maintenance'}</button></form>}{detail.status === 'Completed' && <div className="current-reading-note"><strong>Work completed</strong><p>Completing work does not restart the machine or close a linked alert. A Supervisor can restore normal simulated operation from Machines after all work is finished, then review the alert for closure.</p></div>}{!supervisor && <div className="acknowledged-note">Your Operator account can view this work. Updates require Supervisor access.</div>}</>}</article>
    </section><footer>Maintenance records retain their creator, start/completion actors, timestamps, and completion notes. All changes are saved in the database.</footer>
  </main>
}
