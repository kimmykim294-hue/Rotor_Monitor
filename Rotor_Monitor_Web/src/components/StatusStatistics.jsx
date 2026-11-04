import { useState } from 'react'
import { formatDateTime } from '../api/rotorApi.js'
import { useStatusStatistics } from '../hooks/useStatusStatistics.js'

const labels = { CALCULATE: 'CALCULATE', ALARM: 'Alarm', MAINTENANCE: 'Maintenance' }
const colors = { CALCULATE: '#6d28d9', ALARM: '#c53030', MAINTENANCE: '#a85b00' }

// Mounted only for the selected statistics tab; no background polling.
export default function StatusStatistics({ machineId, status }) {
  const [days, setDays] = useState(1)
  const resource = useStatusStatistics(machineId, days, status)
  const label = labels[status]
  const { data, loading, error } = resource
  const items = data?.items || []
  const max = Math.max(1, ...items.map(item => item.count))
  const formatBucket = value => new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Asia/Bangkok', ...(days === 1 ? { hour: '2-digit', minute: '2-digit', hourCycle: 'h23' } : { day: '2-digit', month: '2-digit' }),
  }).format(new Date(value))

  return <article className="panel chart-panel calibration-chart status-statistics" style={{ '--statistics-color': colors[status] }} aria-busy={loading}>
    <div className="section-head"><div><h2>{label} occurrences</h2><p>{days === 1 ? 'Hourly' : 'Daily'} occurrence count · Thailand time</p></div></div>
    <div className="calibration-period" role="group" aria-label={`${label} statistics period`}>
      {[[1, 'Today'], [7, 'Last 7 days'], [30, 'Last 30 days']].map(([value, label]) => <button key={value} aria-pressed={days === value} onClick={() => setDays(value)}>{label}</button>)}
      <button disabled={loading} onClick={resource.reload}>Refresh</button>
    </div>
    {error && <div className="api-inline-error" role="alert">{error} <button disabled={loading} onClick={resource.reload}>Retry</button></div>}
    {loading && <div role="status">{data ? 'Updating statistics...' : 'Loading statistics...'}</div>}
    {data && <>
          <div className="calibration-metrics"><div><span>Selected period</span><strong>{data.total.toLocaleString()} occurrences</strong></div><div><span>Lifetime occurrences</span><strong>{data.lifetimeCount.toLocaleString()}</strong></div></div>
          {data.total === 0 && <p role="status">No recorded {label} occurrences in this period.</p>}
          <div className="calibration-bars" role="region" aria-label={`${label} occurrences by time; scroll for more`} tabIndex={0}>
            <div className="calibration-bar-track">
              {items.map(item => <div className="calibration-bar-column" key={item.bucketStart} title={`${formatDateTime(item.bucketStart)}: ${item.count} occurrences`}>
                <div className="calibration-bar-area"><div className="calibration-bar" style={{ height: `${item.count / max * 100}%` }}><span>{item.count}</span></div></div>
                <small>{formatBucket(item.bucketStart)}</small>
              </div>)}
            </div>
          </div>
          <p className="calibration-note">Latest occurrence: {data.latestAt ? formatDateTime(data.latestAt) : 'No occurrences yet'}</p>
          <p className="calibration-note">Counts are entries into this status, not completed repairs or calibrations. The graph includes recorded history only; older lifetime totals are not backfilled.</p>
        </>}
  </article>
}
