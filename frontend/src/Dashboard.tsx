import { useEffect, useState } from 'react'
import { ApiError, apiRequest } from './api'
import type { SessionUser } from './api'
import './Dashboard.css'

type Reading = { id: number; temperatureC: number; pressureBar: number; speedRpm: number; status: string; recordedAtUtc: string }
type Thresholds = { minTemperatureC: number; maxTemperatureC: number; minPressureBar: number; maxPressureBar: number; minSpeedRpm: number; maxSpeedRpm: number }
type Machine = { id: string; code: string; name: string; location: string; status: string; condition: string; isSimulated: boolean; simulationScenario: string; thresholds: Thresholds; latest: Reading | null; breaches: { metric: string; value: number; minimum: number; maximum: number }[] }
type DashboardData = { generatedAtUtc: string; machines: Machine[]; summary: { total: number; running: number; attention: number; maintenance: number; stale: number }; simulator: { enabled: boolean; intervalSeconds: number } }
type Props = { user: SessionUser; onSessionExpired: () => void; onViewAlerts: (machineId?: string) => void }

const labels: Record<string, string> = { Normal: 'Normal', Attention: 'Needs attention', Stopped: 'Stopped', Maintenance: 'Maintenance', Stale: 'Readings stale', NoData: 'No readings', UnderMaintenance: 'Maintenance', Running: 'Running' }
const number = (value: number | undefined, digits = 1) => value === undefined ? '—' : value.toLocaleString(undefined, { maximumFractionDigits: digits, minimumFractionDigits: digits })
const time = (value: string) => new Date(value).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' })

function TemperatureChart({ machine, readings }: { machine: Machine; readings: Reading[] }) {
  if (!readings.length) return <div className="chart-empty">Temperature history will appear after readings are received.</div>
  const floor = Math.min(machine.thresholds.minTemperatureC, ...readings.map(reading => reading.temperatureC)) - 5
  const ceiling = Math.max(machine.thresholds.maxTemperatureC, ...readings.map(reading => reading.temperatureC)) + 8
  const y = (value: number) => 150 - (value - floor) / (ceiling - floor) * 126
  const firstTime = new Date(readings[0].recordedAtUtc).getTime()
  const duration = Math.max(new Date(readings[readings.length - 1].recordedAtUtc).getTime() - firstTime, 1)
  const x = (reading: Reading) => 42 + (new Date(reading.recordedAtUtc).getTime() - firstTime) / duration * 536
  const points = readings.map(reading => `${x(reading)},${y(reading.temperatureC)}`).join(' ')
  return <div className="temperature-chart">
    <svg viewBox="0 0 600 180" role="img" aria-label={`Temperature history for ${machine.name}, with minimum and maximum operating thresholds`}>
      {[0, 1, 2, 3].map(index => { const value = floor + (ceiling - floor) * index / 3; return <g key={index}><line x1="42" x2="578" y1={y(value)} y2={y(value)} stroke="#e7ece8" /><text x="2" y={y(value) + 4} className="chart-axis">{value.toFixed(0)}°</text></g> })}
      {[machine.thresholds.minTemperatureC, machine.thresholds.maxTemperatureC].map(bound => <line key={bound} x1="42" x2="578" y1={y(bound)} y2={y(bound)} stroke="#c58340" strokeDasharray="5 5" />)}
      <polygon points={`42,150 ${points} ${x(readings[readings.length - 1])},150`} fill="#e7f2ec" opacity=".65" />
      <polyline points={points} fill="none" stroke="#26775b" strokeWidth="2.5" strokeLinejoin="round" />
      <text x="42" y="176" className="chart-axis">{time(readings[0].recordedAtUtc)}</text><text x="578" y="176" textAnchor="end" className="chart-axis">{time(readings[readings.length - 1].recordedAtUtc)}</text>
    </svg>
    <div className="chart-legend"><span><i />Temperature</span><span><i className="threshold-key" />Operating limits</span><span>Last {readings.length} samples</span></div>
  </div>
}

export default function Dashboard({ user, onSessionExpired, onViewAlerts }: Props) {
  const [data, setData] = useState<DashboardData | null>(null)
  const [error, setError] = useState('')
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [historyResult, setHistoryResult] = useState<{ machineId: string; generation: string | undefined; readings: Reading[]; error: string } | null>(null)
  const [refresh, setRefresh] = useState(0)
  const [search, setSearch] = useState('')
  const [filter, setFilter] = useState('All')
  const [scenarioDraft, setScenarioDraft] = useState<{ machineId: string; value: string } | null>(null)
  const [busy, setBusy] = useState(false)
  const [actionError, setActionError] = useState('')
  const [actionMessage, setActionMessage] = useState('')
  const supervisor = user.roles.includes('Supervisor')
  const selected = data?.machines.find(machine => machine.id === selectedId)
  const scenario = scenarioDraft?.machineId === selected?.id ? scenarioDraft?.value ?? 'Normal' : selected?.simulationScenario ?? 'Normal'
  const history = historyResult?.machineId === selectedId ? historyResult?.readings ?? [] : []
  const historyError = historyResult?.machineId === selectedId ? historyResult?.error ?? '' : ''
  const historyLoading = historyResult?.machineId !== selectedId || historyResult?.generation !== data?.generatedAtUtc

  useEffect(() => {
    const controller = new AbortController()
    let disposed = false
    let next: ReturnType<typeof setTimeout>
    async function load() {
      try {
        const result = await apiRequest<DashboardData>('/api/dashboard', { signal: AbortSignal.any([controller.signal, AbortSignal.timeout(12000)]) })
        if (!disposed) {
          setData(result); setError('')
          setSelectedId(previous => result.machines.some(machine => machine.id === previous) ? previous : (result.machines.find(machine => machine.condition === 'Attention') ?? result.machines[0])?.id ?? null)
        }
      } catch (failure) {
        if (!disposed) {
          if (failure instanceof ApiError && failure.status === 401) onSessionExpired()
          else setError('Unable to refresh machine data. Any values shown are from the last successful update.')
        }
      } finally { if (!disposed) next = setTimeout(() => void load(), 5000) }
    }
    void load()
    return () => { disposed = true; clearTimeout(next); controller.abort() }
  }, [refresh, onSessionExpired])

  useEffect(() => {
    if (!selectedId) return
    const controller = new AbortController()
    let disposed = false
    void apiRequest<Reading[]>(`/api/machines/${selectedId}/telemetry?limit=60`, { signal: AbortSignal.any([controller.signal, AbortSignal.timeout(12000)]) })
      .then(result => { if (!disposed) setHistoryResult({ machineId: selectedId, generation: data?.generatedAtUtc, readings: result, error: '' }) })
      .catch((failure: unknown) => { if (!disposed) { setHistoryResult({ machineId: selectedId, generation: data?.generatedAtUtc, readings: [], error: 'Temperature history is temporarily unavailable.' }); if (failure instanceof ApiError && failure.status === 401) onSessionExpired() } })
    return () => { disposed = true; controller.abort() }
  }, [selectedId, data?.generatedAtUtc, onSessionExpired])

  async function changeScenario() {
    if (!selected) return
    setBusy(true); setActionError(''); setActionMessage('')
    try {
      await apiRequest<void>(`/api/simulation/machines/${selected.id}/scenario`, { method: 'POST', body: JSON.stringify({ scenario }) })
      setActionMessage('Scenario applied. A new reading was saved.'); setScenarioDraft(null); setRefresh(value => value + 1)
    } catch (failure) {
      if (failure instanceof ApiError && failure.status === 401) onSessionExpired()
      setActionError(failure instanceof ApiError ? failure.message : 'Unable to apply the scenario. Please try again.')
    } finally { setBusy(false) }
  }

  const visible = data?.machines.filter(machine => {
    const matchesSearch = `${machine.code} ${machine.name} ${machine.location}`.toLowerCase().includes(search.toLowerCase())
    return matchesSearch && (filter === 'All' || machine.condition === filter || machine.status === filter)
  }) ?? []

  return <main className="dashboard-layout">
    <div className="dashboard-heading"><div><p className="eyebrow">PLANT HEALTH / LIVE OVERVIEW</p><h1>Machine overview</h1><p className="dashboard-subtitle">Welcome, {user.displayName}. Here’s the latest from your factory floor.</p></div><div className="dashboard-meta"><span className={`live-label ${error ? 'disconnected' : ''}`}><i />{error ? 'Update interrupted' : data ? 'Connected to API' : 'Connecting...'}</span><span>{data ? `Updated ${time(data.generatedAtUtc)}` : 'Waiting for data'}</span><button onClick={() => setRefresh(value => value + 1)}>Refresh</button></div></div>
    {error && <p className="error-message" role="alert">{error}</p>}
    <div className="demo-banner"><span className="demo-tag">SIMULATED DATA</span><span>{data?.simulator.enabled ? `Demo readings generated every ${data.simulator.intervalSeconds} seconds.` : 'The live simulator is disabled or not yet connected.'} All machine limits are fictional assessment rules.</span><span className="role-label">{supervisor ? 'Supervisor' : 'Operator'}</span></div>
    {!data ? <section className="loading-panel" role="status">{error ? 'Machine data is unavailable. Check the backend and SQL Server, then select Refresh.' : 'Loading machines and their latest readings...'}</section> : <>
      <section className="summary-grid" aria-label="Plant summary">
        {[['Total machines', data.summary.total, 'Across the demo plant'], ['Running', data.summary.running, 'Currently operating'], ['Needs attention', data.summary.attention, 'Latest readings outside limits'], ['In maintenance', data.summary.maintenance, 'Not currently operating']].map(([label, value, note]) => <article className="summary-card" key={label}><span>{label}</span><strong>{value}</strong><small>{note}</small></article>)}
      </section>
      {data.summary.stale > 0 && <p className="stale-notice" role="status">{data.summary.stale} machine(s) have missing readings or readings more than 30 seconds old.</p>}
      <section className="machines-panel" aria-labelledby="machines-title">
        <div className="panel-toolbar"><div><h2 id="machines-title">Factory machines</h2><p>Select a machine to inspect its recent readings.</p></div><div className="machine-filters"><input aria-label="Search machines" type="search" placeholder="Search machines or location" value={search} onChange={event => setSearch(event.target.value)} /><select aria-label="Filter machines by condition" value={filter} onChange={event => setFilter(event.target.value)}><option value="All">All conditions</option><option value="Attention">Needs attention</option><option value="Running">Running</option><option value="Stopped">Stopped</option><option value="Maintenance">Maintenance</option><option value="Stale">Stale readings</option><option value="NoData">No readings</option></select></div></div>
        <div className="table-scroll"><table className="machine-table"><thead><tr><th>Machine / location</th><th>Condition</th><th>Temperature</th><th>Pressure</th><th>Speed</th><th>Last reading</th></tr></thead><tbody>{visible.map(machine => <tr key={machine.id} className={selectedId === machine.id ? 'selected-row' : ''}><td><button className="machine-link" aria-label={`View ${machine.name}`} aria-pressed={selectedId === machine.id} onClick={() => { setSelectedId(machine.id); setScenarioDraft(null); setActionError(''); setActionMessage('') }}><strong>{machine.name}</strong><span>{machine.code} · {machine.location}</span></button></td><td><span className={`condition-badge condition-${machine.condition.toLowerCase()}`}>{labels[machine.condition] ?? machine.condition}</span></td><td className={machine.breaches.some(breach => breach.metric === 'Temperature') ? 'breached-value' : ''}>{number(machine.latest?.temperatureC)} <small>°C</small></td><td>{number(machine.latest?.pressureBar, 2)} <small>bar</small></td><td>{number(machine.latest?.speedRpm, 0)} <small>rpm</small></td><td className="reading-time">{machine.latest ? time(machine.latest.recordedAtUtc) : 'No readings'}</td></tr>)}</tbody></table>{visible.length === 0 && <p className="empty-machines">No machines match your search and condition filter.</p>}</div>
      </section>
      {selected && <section className="detail-grid" aria-label={`${selected.name} details`}>
        <article className="detail-panel"><div className="detail-heading"><div><p className="eyebrow">{selected.code} / RECENT HISTORY</p><h2>{selected.name}</h2></div><div className="detail-heading-actions"><button onClick={() => onViewAlerts(selected.id)}>View machine alerts</button><span className={`condition-badge condition-${selected.condition.toLowerCase()}`}>{labels[selected.condition]}</span></div></div>
          <div className="metric-strip"><div><span>Temperature</span><strong>{number(selected.latest?.temperatureC)} <small>°C</small></strong><small>Limit: {selected.thresholds.minTemperatureC}–{selected.thresholds.maxTemperatureC} °C</small></div><div><span>Pressure</span><strong>{number(selected.latest?.pressureBar, 2)} <small>bar</small></strong><small>Limit: {selected.thresholds.minPressureBar}–{selected.thresholds.maxPressureBar} bar</small></div><div><span>Speed</span><strong>{number(selected.latest?.speedRpm, 0)} <small>rpm</small></strong><small>Limit: {selected.thresholds.minSpeedRpm}–{selected.thresholds.maxSpeedRpm} rpm</small></div></div>
          {selected.breaches.length > 0 && <p className="threshold-notice">Outside limits: {selected.breaches.map(breach => breach.metric.toLowerCase()).join(', ')}. This indicates a threshold breach. Open the machine alerts to review saved incidents.</p>}
          <div className="chart-heading"><h3>Temperature trend</h3><span>{historyLoading ? 'Updating history...' : 'Saved readings from SQL Server'}</span></div>
          {historyError ? <p className="error-message" role="alert">{historyError}</p> : <TemperatureChart machine={selected} readings={history} />}
        </article>
        <aside className="simulation-panel"><p className="eyebrow">DEMO CONTROLS</p><h2>Explore a machine scenario</h2><p>Change simulated conditions and see the stored readings update on the dashboard.</p>
          {supervisor ? <form onSubmit={event => { event.preventDefault(); void changeScenario() }}><label htmlFor="scenario">Scenario for {selected.name}</label><select id="scenario" value={scenario} onChange={event => setScenarioDraft({ machineId: selected.id, value: event.target.value })} disabled={busy || !data.simulator.enabled || !selected.isSimulated}><option value="Normal">Normal operation</option><option value="HighTemperature">High temperature</option><option value="Stopped">Machine stopped</option><option value="Maintenance">Under maintenance</option></select><button className="primary-button" disabled={busy || !data.simulator.enabled || !selected.isSimulated}>{busy ? 'Applying...' : 'Apply scenario'}</button></form> : <div className="restricted-note"><strong>Supervisor access required</strong><p>Your Operator account can view all readings. Sign in as a Supervisor to change demo scenarios.</p></div>}
          {actionError && <p className="error-message" role="alert">{actionError}</p>}{actionMessage && <p className="success-message" role="status">{actionMessage}</p>}
          <p className="simulation-footnote">These controls generate mock readings only. Use Maintenance to create and track work records.</p>
        </aside>
      </section>}
      <footer>Readings are simulated and saved in the database. Dashboard refreshes every 5 seconds. No real equipment is connected.</footer>
    </>}
  </main>
}
