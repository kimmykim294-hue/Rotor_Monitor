import './MachineStatusDuration.css'

const statuses = { RUN: ['Online', '#16865f'], STANDBY: ['Idle', '#4e8ff0'], ERROR: ['Alarm', '#df6262'], OFFLINE: ['Offline', '#8d9aab'], MAINTENANCE: ['Maintenance', '#e9a43d'], CALCULATE: ['CALCULATE', '#9870e5'], NOT_ASSIGNED: ['Other process', '#b8ccc5'], UNKNOWN: ['No data', '#e4ebe8'] }
const views = [['attention', 'Needs attention'], ['latest', 'Latest status'], ['name', 'Machine name'], ['availability', 'Lowest availability']]
const time = seconds => seconds > 0 && seconds < 60 ? '<1m' : seconds >= 3600 ? `${Math.floor(seconds / 3600)}h ${Math.floor(seconds % 3600 / 60)}m` : `${Math.floor(seconds / 60)}m`

export function MachineDurationPanel({ data, loading, error, days, view, page, onView, onPage, openMachine, openAllMachines }) {
  const rows = data?.items || []
  const count = data?.total || 0
  const period = Math.max(0, (Date.parse(data?.to) - Date.parse(data?.from)) / 1000) || 0
  const updated = data?.to ? new Date(data.to).toLocaleTimeString('en-GB', { timeZone: 'Asia/Bangkok' }) : '—'
  return <article className="visual-panel machine-duration-panel" aria-busy={loading}>
    <div className="visual-heading">
      <div><h2>Machine Status Duration</h2><p>{days === 1 ? 'Today' : `Last ${days} days`} · Time in each status</p></div>
      <div className={`md-refresh ${error ? 'is-stale' : ''}`}><span><i/>{error ? 'UPDATE DELAYED' : 'AUTO · 30s'}</span><small>Updated {updated}</small></div>
    </div>
    <div className="md-tabs" role="group" aria-label="Sort machines">{views.map(([value, label]) => <button key={value} aria-pressed={view === value} onClick={() => onView(value)}>{label}</button>)}</div>
    <div className="md-legend">{Object.entries(statuses).map(([status, [label, color]]) => <span key={status}><i style={{ background: color }}/>{label}</span>)}</div>
    {error && <p className="md-error" role="status">{error}{data ? ' Showing the last successful update.' : ''}</p>}
    <div className="md-rows">{rows.map(machine => {
      const values = Object.entries(machine.values).filter(([, seconds]) => seconds > 0)
      const noHistory = !values.length || values.every(([status]) => status === 'UNKNOWN')
      const availability = Number.isFinite(machine.availability) ? Math.max(0, Math.min(100, machine.availability * 100)) : null
      return <button className={`md-row ${noHistory ? 'md-no-history' : ''}`} key={machine.id} onClick={() => openMachine(machine.id)} aria-label={`View ${machine.name} status history`}>
        <span className="md-identity"><strong>{machine.name}</strong><small>{machine.id}</small></span>
        <span className="md-distribution">
          <span className="md-bar">{noHistory ? <span className="md-awaiting">No recorded history</span> : values.map(([status, seconds]) => <i key={status} title={`${statuses[status]?.[0] || status}: ${time(seconds)}`} style={{ width: `${period ? seconds / period * 100 : 0}%`, background: statuses[status]?.[1] || '#e4ebe8' }}/>)}</span>
          <span className="md-times">{values.map(([status, seconds]) => <span key={status}><i style={{ background: statuses[status]?.[1] || '#e4ebe8' }}/>{statuses[status]?.[0] || status}<b>{time(seconds)}</b></span>)}</span>
        </span>
        <span className="md-rate"><b>{availability === null ? '—' : `${availability.toFixed(1)}%`}</b><small>{availability === null ? 'No data' : 'Online'}</small></span>
      </button>
    })}</div>
    {loading ? <div className="md-empty">Loading machine durations...</div> : !rows.length && !error && <div className="md-empty">No machines available.</div>}
    <footer className="md-footer"><span><b>{count ? page * 5 + 1 : 0}–{Math.min(count, page * 5 + rows.length)}</b> of {count} machines</span><div><button disabled={loading || page === 0} onClick={() => onPage(page - 1)}>Previous</button><button disabled={loading || (page + 1) * 5 >= count} onClick={() => onPage(page + 1)}>Next</button><button className="md-view-all" onClick={openAllMachines}>View all machines →</button></div></footer>
  </article>
}
