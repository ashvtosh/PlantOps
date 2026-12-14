import { useEffect, useState } from 'react'
import { ApiError, apiRequest } from './api'
import type { MaintenanceRecord } from './Maintenance'
import './Alerts.css'

type AlertItem = {
  id: string; machineId: string; machineCode: string; machineName: string; metric: string; severity: string;
  status: string; message: string; observedValue: number; thresholdValue: number; raisedAtUtc: string;
  acknowledgedAtUtc: string | null; acknowledgedByUserId: string | null; acknowledgedByName: string | null;
  closedAtUtc: string | null; closedByName: string | null; closureNotes: string | null; rowVersion: string
}
type AlertList = { items: AlertItem[]; total: number; offset: number; limit: number; counts: { active: number; acknowledged: number; closed: number } }
type Reading = { id: number; temperatureC: number; pressureBar: number; speedRpm: number; recordedAtUtc: string }
type Notification = { enabled: boolean; status: string; attempts: number; sentAtUtc: string | null; lastAttemptAtUtc: string | null; nextAttemptAtUtc: string | null; lastError: string | null }
type AlertDetail = { alert: AlertItem; triggerReading: Reading; currentCondition: string; latestReading: Reading | null; maintenance: MaintenanceRecord[]; canClose: boolean; closureBlockReason: string | null; notification: Notification }
type MachineOption = { id: string; code: string; name: string }
type Props = { initialMachineId?: string; initialAlertId?: string; supervisor: boolean; onOpenMaintenance: (machineId?: string, alertId?: string) => void; onSessionExpired: () => void }

const dateTime = (value: string) => new Date(value).toLocaleString([], { dateStyle: 'medium', timeStyle: 'medium' })
const unit = (metric: string) => metric === 'Temperature' ? '°C' : metric === 'Pressure' ? 'bar' : 'rpm'
const displayValue = (value: number) => value.toLocaleString(undefined, { maximumFractionDigits: 3 })
const conditions: Record<string, string> = { Normal: 'Normal', Attention: 'Needs attention', Stopped: 'Stopped', Maintenance: 'Under maintenance', Stale: 'Readings stale', NoData: 'No current readings' }

export default function Alerts({ initialMachineId, initialAlertId, supervisor, onOpenMaintenance, onSessionExpired }: Props) {
  const [status, setStatus] = useState('Open')
  const [severity, setSeverity] = useState('All')
  const [machineId, setMachineId] = useState(initialMachineId ?? '')
  const [offset, setOffset] = useState(0)
  const [machines, setMachines] = useState<MachineOption[]>([])
  const [snapshot, setSnapshot] = useState<{ data: AlertList; updatedAt: string } | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(initialAlertId ?? null)
  const [detailSnapshot, setDetailSnapshot] = useState<{ id: string; data: AlertDetail | null; error: string } | null>(null)
  const [error, setError] = useState('')
  const [refresh, setRefresh] = useState(0)
  const [busy, setBusy] = useState(false)
  const [feedback, setFeedback] = useState<{ id: string; message: string; error: boolean } | null>(null)
  const [closureDraft, setClosureDraft] = useState<{ id: string; value: string } | null>(null)
  const data = snapshot?.data
  const detail = detailSnapshot?.id === selectedId ? detailSnapshot?.data : null
  const detailError = detailSnapshot?.id === selectedId ? detailSnapshot?.error : ''
  const activeFeedback = feedback?.id === selectedId ? feedback : null
  const closureNotes = closureDraft?.id === selectedId ? closureDraft?.value ?? '' : ''

  useEffect(() => {
    const controller = new AbortController()
    void apiRequest<MachineOption[]>('/api/machines', { signal: controller.signal })
      .then(setMachines).catch((failure: unknown) => { if (!controller.signal.aborted && failure instanceof ApiError && failure.status === 401) onSessionExpired() })
    return () => controller.abort()
  }, [onSessionExpired])

  useEffect(() => {
    const controller = new AbortController()
    let disposed = false
    let next: ReturnType<typeof setTimeout>
    async function load() {
      const query = new URLSearchParams({ status, limit: '25', offset: String(offset) })
      if (machineId) query.set('machineId', machineId)
      if (severity !== 'All') query.set('severity', severity)
      try {
        const result = await apiRequest<AlertList>(`/api/alerts?${query}`, { signal: AbortSignal.any([controller.signal, AbortSignal.timeout(12000)]) })
        if (!disposed) {
          setSnapshot({ data: result, updatedAt: new Date().toISOString() }); setError('')
          setSelectedId(previous => previous ?? result.items[0]?.id ?? null)
        }
      } catch (failure) {
        if (!disposed) {
          if (failure instanceof ApiError && failure.status === 401) onSessionExpired()
          else setError('Unable to refresh alerts. Any list shown is from the last successful update.')
        }
      } finally { if (!disposed) next = setTimeout(() => void load(), 5000) }
    }
    void load()
    return () => { disposed = true; clearTimeout(next); controller.abort() }
  }, [status, machineId, severity, offset, refresh, onSessionExpired])

  useEffect(() => {
    if (!selectedId) return
    const controller = new AbortController()
    void apiRequest<AlertDetail>(`/api/alerts/${selectedId}`, { signal: AbortSignal.any([controller.signal, AbortSignal.timeout(12000)]) })
      .then(result => { if (!controller.signal.aborted) setDetailSnapshot({ id: selectedId, data: result, error: '' }) })
      .catch((failure: unknown) => {
        if (!controller.signal.aborted) {
          if (failure instanceof ApiError && failure.status === 401) onSessionExpired()
          else setDetailSnapshot({ id: selectedId, data: null, error: 'Unable to load this alert. Refresh or select another alert.' })
        }
      })
    return () => controller.abort()
  }, [selectedId, snapshot?.updatedAt, onSessionExpired])

  function resetSelection() { setOffset(0); setSelectedId(null); setFeedback(null); setSnapshot(null) }

  async function acknowledge() {
    if (!detail) return
    const id = detail.alert.id
    setBusy(true); setFeedback(null)
    try {
      await apiRequest<void>(`/api/alerts/${id}/acknowledge`, { method: 'POST', body: JSON.stringify({ rowVersion: detail.alert.rowVersion }) })
      const updated = await apiRequest<AlertDetail>(`/api/alerts/${id}`)
      setDetailSnapshot({ id, data: updated, error: '' })
      setFeedback({ id, message: 'Acknowledged. The alert remains open until the issue is handled and closed.', error: false })
      setRefresh(value => value + 1)
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired()
      setFeedback({ id, message: failure instanceof ApiError && failure.status === 409
        ? 'This alert changed while you were viewing it. Refreshing its latest details.'
        : failure instanceof ApiError ? failure.message : 'Unable to acknowledge the alert. Please try again.', error: true })
      setRefresh(value => value + 1)
    } finally { setBusy(false) }
  }

  async function closeAlert() {
    if (!detail) return
    const id = detail.alert.id
    setBusy(true); setFeedback(null)
    try {
      await apiRequest<void>(`/api/alerts/${id}/close`, { method: 'POST', body: JSON.stringify({ rowVersion: detail.alert.rowVersion, notes: closureNotes }) })
      const updated = await apiRequest<AlertDetail>(`/api/alerts/${id}`)
      setDetailSnapshot({ id, data: updated, error: '' }); setClosureDraft(null)
      setFeedback({ id, message: 'Alert closed. Its original reading, acknowledgement, and closure record are retained.', error: false })
      setRefresh(value => value + 1)
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired()
      setFeedback({ id, message: failure instanceof ApiError ? failure.message : 'Unable to close this alert. Refresh and try again.', error: true }); setRefresh(value => value + 1)
    } finally { setBusy(false) }
  }

  const currentValue = detail?.latestReading
    ? detail.alert.metric === 'Temperature' ? detail.latestReading.temperatureC : detail.alert.metric === 'Pressure' ? detail.latestReading.pressureBar : detail.latestReading.speedRpm
    : null

  return <main className="dashboard-layout">
    <div className="dashboard-heading"><div><p className="eyebrow">PLANT HEALTH / ALERT RESPONSE</p><h1>Alerts</h1><p className="dashboard-subtitle">Review saved threshold breaches and record who has seen them.</p></div><div className="dashboard-meta"><span className={`live-label ${error ? 'disconnected' : ''}`}><i />{error ? 'Update interrupted' : 'Refreshes every 5 seconds'}</span><button onClick={() => setRefresh(value => value + 1)}>Refresh alerts</button></div></div>
    {error && <p className="error-message" role="alert">{error}</p>}
    {data && <section className="summary-grid" aria-label="Alert summary">
      {[['Open alerts', data.counts.active + data.counts.acknowledged, 'Active and acknowledged'], ['Awaiting acknowledgement', data.counts.active, 'New problems to review'], ['Acknowledged', data.counts.acknowledged, 'Seen, still open'], ['Closed', data.counts.closed, 'Retained in the history']].map(([label, value, note]) => <article className="summary-card" key={label}><span>{label}</span><strong>{value}</strong><small>{note}</small></article>)}
    </section>}
    <div className="alert-filter-bar"><div><label htmlFor="alert-status">Status</label><select id="alert-status" value={status} onChange={event => { setStatus(event.target.value); resetSelection() }}><option value="Open">All open</option><option value="Active">Awaiting acknowledgement</option><option value="Acknowledged">Acknowledged</option><option value="Closed">Closed</option><option value="All">All statuses</option></select></div><div><label htmlFor="alert-machine">Machine</label><select id="alert-machine" value={machineId} onChange={event => { setMachineId(event.target.value); resetSelection() }}><option value="">All machines</option>{machines.map(machine => <option key={machine.id} value={machine.id}>{machine.code} / {machine.name}</option>)}</select></div><div><label htmlFor="alert-severity">Severity</label><select id="alert-severity" value={severity} onChange={event => { setSeverity(event.target.value); resetSelection() }}><option value="All">All severities</option><option value="Warning">Warning</option><option value="Critical">Critical</option></select></div><p>Summary counts follow the machine and severity filters.</p></div>
    <section className="alert-grid" aria-label="Alert list and details">
      <div className="alert-list-panel"><div className="alert-panel-heading"><h2>Saved alerts</h2><span>{data ? `${data.total} matching` : 'Loading...'}</span></div>
        {!data ? <p className="alert-empty" role="status">{error ? 'Alerts are unavailable. Check the backend and database, then refresh.' : 'Loading saved alerts...'}</p> : <>
          <div className="alert-list">{data.items.map(alert => <button key={alert.id} className={`alert-list-item ${selectedId === alert.id ? 'alert-selected' : ''}`} onClick={() => { setSelectedId(alert.id); setFeedback(null) }} aria-pressed={selectedId === alert.id}><span className="alert-item-top"><strong>{alert.machineName}</strong><span className={`severity-badge severity-${alert.severity.toLowerCase()}`}>{alert.severity}</span></span><span className="alert-item-message">{alert.metric} {displayValue(alert.observedValue)} {unit(alert.metric)} {alert.observedValue < alert.thresholdValue ? 'below' : 'above'} {displayValue(alert.thresholdValue)} {unit(alert.metric)}</span><span className="alert-item-bottom"><span>{alert.machineCode} · {dateTime(alert.raisedAtUtc)}</span><span className={`alert-status status-${alert.status.toLowerCase()}`}>{alert.status === 'Active' ? 'Awaiting acknowledgement' : alert.status}</span></span></button>)}</div>
          {data.items.length === 0 && <div className="alert-empty"><strong>No matching alerts</strong><p>Try another filter, or use a Supervisor account to simulate a high-temperature reading.</p></div>}
          <div className="alert-pagination"><span>{data.items.length ? `${offset + 1}–${offset + data.items.length} of ${data.total}` : '0 results'}</span><div><button disabled={offset === 0} onClick={() => { setOffset(Math.max(0, offset - 25)); setSelectedId(null) }}>Previous</button><button disabled={offset + data.limit >= data.total} onClick={() => { setOffset(offset + 25); setSelectedId(null) }}>Next</button></div></div>
        </>}
      </div>
      <article className="alert-detail-panel" aria-labelledby="alert-detail-title">
        {!selectedId ? <div className="alert-empty"><h2 id="alert-detail-title">Select an alert</h2><p>Its saved reading, acknowledgement, and current machine condition will appear here.</p></div> : detailError ? <p className="error-message" role="alert">{detailError}</p> : !detail ? <p className="alert-empty" role="status">Loading alert details...</p> : <>
          <p className="eyebrow">{detail.alert.machineCode} / ALERT DETAILS</p><div className="alert-detail-heading"><h2 id="alert-detail-title">{detail.alert.machineName}</h2><span className={`severity-badge severity-${detail.alert.severity.toLowerCase()}`}>{detail.alert.severity}</span></div>
          <p className="alert-detail-message">{detail.alert.message}</p>
          <div className="alert-values"><div><span>Observed {detail.alert.metric.toLowerCase()}</span><strong>{displayValue(detail.alert.observedValue)} <small>{unit(detail.alert.metric)}</small></strong></div><div><span>Breached limit</span><strong>{displayValue(detail.alert.thresholdValue)} <small>{unit(detail.alert.metric)}</small></strong></div></div>
          <div className="current-reading-note"><strong>Current machine condition: {conditions[detail.currentCondition] ?? detail.currentCondition}</strong><p>{currentValue !== null && detail.latestReading ? `${detail.alert.metric}: ${displayValue(currentValue)} ${unit(detail.alert.metric)} at ${dateTime(detail.latestReading.recordedAtUtc)}.` : 'No current machine reading is available.'} The original alert is retained when readings change.</p></div>
          <h3 className="alert-section-title">Response history</h3><ol className="alert-timeline"><li><strong>Alert raised</strong><span>{dateTime(detail.alert.raisedAtUtc)}</span><p>Saved from the threshold-breaching machine reading.</p></li>{detail.alert.acknowledgedAtUtc ? <li><strong>Acknowledged by {detail.alert.acknowledgedByName || 'a recorded user'}</strong><span>{dateTime(detail.alert.acknowledgedAtUtc)}</span><p>Awareness recorded. Acknowledgement does not resolve the machine problem.</p></li> : <li className="timeline-pending"><strong>{detail.alert.status === 'Closed' ? 'No acknowledgement recorded' : 'Awaiting acknowledgement'}</strong><p>An Operator or Supervisor can record that this alert has been seen.</p></li>}{detail.alert.closedAtUtc && <li><strong>Closed by {detail.alert.closedByName || 'a recorded Supervisor'}</strong><span>{dateTime(detail.alert.closedAtUtc)}</span><p className="preserve-lines">{detail.alert.closureNotes}</p></li>}</ol>
          <section className="notification-panel" aria-label="External notification delivery"><div><h3>External notification</h3><span className={`delivery-state delivery-${detail.notification.status.toLowerCase()}`}>{detail.notification.status === 'NotQueued' ? 'Not queued' : detail.notification.status}</span></div>{detail.notification.status === 'NotQueued' ? <p>{detail.notification.enabled ? 'This alert was raised before notification sending was enabled. Only newly raised alerts are sent.' : 'Notification sending was disabled when this alert was raised.'}</p> : <><p>{detail.notification.status === 'Sent' ? `Receiver accepted this alert at ${detail.notification.sentAtUtc ? dateTime(detail.notification.sentAtUtc) : 'the recorded delivery time'}.` : detail.notification.status === 'Failed' ? 'Notification could not be delivered within the allowed attempts. The alert is still saved and available for response.' : detail.notification.enabled ? 'Delivery is queued or in progress. Temporary failures are retried automatically.' : 'Delivery is paused because notification sending is disabled.'}</p><p>Attempts: {detail.notification.attempts}{detail.notification.nextAttemptAtUtc && detail.notification.enabled ? ` · Next attempt after ${dateTime(detail.notification.nextAttemptAtUtc)}` : ''}</p>{detail.notification.lastError && <p className="delivery-error">{detail.notification.lastError}</p>}</>}</section>
          <section className="linked-work"><h3>Linked maintenance</h3>{detail.maintenance.length === 0 ? <p>No maintenance work is linked to this alert.</p> : detail.maintenance.map(record => <div className="linked-work-row" key={record.id}><span>{record.title}</span><span className={`work-status work-${record.status.toLowerCase()}`}>{record.status === 'InProgress' ? 'In progress' : record.status}</span></div>)}<div className="linked-work-actions"><button onClick={() => onOpenMaintenance(detail.alert.machineId, detail.alert.id)}>View linked work</button>{supervisor && detail.alert.status !== 'Closed' && <button onClick={() => onOpenMaintenance(detail.alert.machineId, detail.alert.id)}>Create linked maintenance</button>}</div></section>
          {activeFeedback && <p className={activeFeedback.error ? 'error-message' : 'success-message'} role={activeFeedback.error ? 'alert' : 'status'}>{activeFeedback.message}</p>}
          {detail.alert.status === 'Active' ? <div className="acknowledge-action"><p>Acknowledge only after you have reviewed this alert.</p><button className="primary-button" disabled={busy} onClick={() => void acknowledge()}>{busy ? 'Recording acknowledgement...' : 'Acknowledge alert'}</button></div> : <div className="acknowledged-note">{detail.alert.status === 'Acknowledged' ? 'This alert is acknowledged and remains open.' : 'This alert is closed and retained for reference.'}</div>}
          {supervisor && detail.alert.status === 'Acknowledged' && <form className="close-alert-form" onSubmit={event => { event.preventDefault(); void closeAlert() }}><h3 className="alert-section-title">Supervisor closure</h3><p>Close only after the issue has been handled and recent running readings are normal.</p>{detail.closureBlockReason && <p className="closure-block-reason">{detail.closureBlockReason}</p>}<label htmlFor="closure-notes">Closure notes</label><textarea id="closure-notes" required minLength={5} maxLength={2000} value={closureNotes} onChange={event => setClosureDraft({ id: detail.alert.id, value: event.target.value })} disabled={busy} placeholder="Explain the resolution and verification performed." /><button className="primary-button" disabled={busy || !detail.canClose}>{busy ? 'Saving...' : 'Close alert'}</button></form>}
        </>}
      </article>
    </section>
    <footer>Alerts and acknowledgements are saved in the database. Acknowledgement records awareness; it does not close an alert.</footer>
  </main>
}
