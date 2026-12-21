import WorkOrderLink from '../components/WorkOrderLink.jsx'
import { useRef, useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { Icon } from '../components/Dashboard.jsx'
import './UpcomingWorkOrders.css'
import './UpcomingWorkOrders.parts.css'

const planningStatuses = {
  Unproduced: { label: 'NOT OPEN', style: 'not-open' },
  InProduction: { label: 'IN PRODUCTION', style: 'in-production' },
  Paused: { label: 'PAUSED', style: 'paused' },
  Closed: { label: 'CLOSED', style: 'closed' },
}
const unavailable = { label: '\u2014', style: 'unavailable' }

export default function UpcomingWorkOrders() {
  const refreshedDays = useRef(0)
  const [days, setDays] = useState('')
  const [line, setLine] = useState('')
  const [workOrder, setWorkOrder] = useState('')
  const [result, setResult] = useState(null)
  const [loading, setLoading] = useState(false)
  const [syncing, setSyncing] = useState(false)
  const [notice, setNotice] = useState('')
  const [error, setError] = useState('')
  const lineResource = useApiResource(options => rotorApi.planningLines(options), [])
  async function load() {
    const exactWorkOrder = workOrder.trim()
    if ((!exactWorkOrder && (!line || !days)) || loading) return
    setLoading(true); setError(''); setNotice('')
    try {
      if (exactWorkOrder) {
        await rotorApi.searchPlanningWorkOrder(exactWorkOrder)
        setResult(await rotorApi.upcomingPlanning({ workOrder: exactWorkOrder, days: Number(days) || 14 }))
      } else {
        const filters = { days: Number(days), lineCode: line }
        let page = await rotorApi.upcomingPlanning(filters)
        // Refresh pre-migration rows once per window, never one request per WO.
        if (refreshedDays.current < filters.days && page.lines.some(group => group.items.some(item => item.scheduleFlag == null))) {
          try {
            await rotorApi.syncPlanning(filters.days)
            refreshedDays.current = filters.days
            page = await rotorApi.upcomingPlanning(filters)
          } catch (refreshError) {
            setError(refreshError.message || 'Could not refresh Planning flags.')
          }
        }
        setResult(page)
      }
    }
    catch (requestError) { setResult(null); setError(requestError.message || 'Could not load schedules.') }
    finally { setLoading(false) }
  }
  async function sync() {
    if (syncing) return
    setSyncing(true); setNotice(''); setError('')
    try { await rotorApi.syncPlanning(Number(days) || 7); setNotice('Planning sync completed. Press Search to refresh the table.') }
    catch (requestError) { setError(requestError.message || 'Planning sync did not complete.') }
    finally { setSyncing(false) }
  }
  const items = result?.lines?.flatMap(group => group.items) || []
  const productionDate = value => new Intl.DateTimeFormat('en-GB', {
    day: '2-digit', month: 'short', year: 'numeric', hour: '2-digit', minute: '2-digit', hour12: false,
  }).format(new Date(value)).replace(',', ' ·')
  const progress = item => {
    const target = Number(item.partTargetTotal) || 0
    const actual = Number(item.productionQty) || 0
    return { actual, target, percent: target > 0 ? Math.min(100, Math.round(actual * 1000 / target) / 10) : 0 }
  }
  return <div className="upcoming-page">
    <div className="upcoming-head"><div><span>PLANNING / PREPARATION</span><h1>Schedules Work Order</h1><p>Prepared schedules are recommendations. The WO sent by the machine remains authoritative.</p></div><div className="upcoming-head-actions"><a href="/model-profiles"><Icon name="profile" size={17}/>Model Profile Center</a><button onClick={sync} disabled={syncing}><Icon name="refresh" size={17}/>{syncing ? 'Syncing…' : 'Sync now'}</button></div></div>
    <div className="upcoming-filters">
      <label>Line<select value={line} onChange={event => { setLine(event.target.value); setResult(null) }}><option value="">Select line</option>{(lineResource.data?.lines || []).map(value => <option key={value} value={value}>{value}</option>)}</select></label>
      <label>Window<select value={days} onChange={event => { setDays(event.target.value); setResult(null) }}><option value="">Select window</option><option value="3">3 days</option><option value="7">7 days</option><option value="14">14 days</option></select></label>
      <label className="upcoming-wo-search">Work order<input value={workOrder} onChange={event => { setWorkOrder(event.target.value); setResult(null) }} onKeyDown={event => { if (event.key === 'Enter') load() }} placeholder="Enter WO number" maxLength="100"/></label>
      {workOrder.trim() && <button className="upcoming-search" onClick={load} disabled={loading}>{loading ? 'Loading…' : 'Find WO'}</button>}
      <button className="upcoming-search" onClick={load} disabled={!line || !days || loading}>{loading ? 'Loading…' : 'Search'}</button>
      {result && <span>{result.count} WO</span>}
    </div>
    {notice && <div className="upcoming-notice">{notice}</div>}
    {(error || lineResource.error) && <div className="upcoming-error">{error || lineResource.error}</div>}
    {!result && !loading ? <div className="upcoming-empty">Select a line and date window, then press Search.</div> : result && items.length === 0 ? <div className="upcoming-empty">No schedules match the selected filters.</div> : result && <div className="upcoming-table-wrap"><table className="upcoming-table">
      <colgroup><col className="col-schedule"/><col className="col-wo"/><col className="col-model"/><col className="col-part"/><col className="col-wo-target"/><col className="col-progress"/><col className="col-readiness"/></colgroup>
      <thead><tr><th>Production date</th><th>Work order</th><th>Model</th><th>Rotor parts</th><th>WO target</th><th>Production</th><th>Status</th></tr></thead>
      <tbody>{items.map(item => { const current = progress(item)
        const status = planningStatuses[item.scheduleFlag] ?? unavailable
        return <tr key={item.id} className={status.style === 'not-open' ? 'work-not-opened-row' : undefined}>
        <td className="schedule-cell"><time dateTime={item.dpsStartDate}>{productionDate(item.dpsStartDate)}</time></td>
        <td className="wo-cell"><strong><WorkOrderLink value={item.workOrder}/></strong></td><td className="model-cell">{item.model || '—'}</td>
        <td><div className="parts-list">{item.partTargets?.length ? item.partTargets.map(part => <div className="part-line" key={part.partNo}><strong>{part.partNo}</strong>{part.partName && <span>{part.partName}</span>}<small>Part target: <b>{part.planQty.toLocaleString()} pcs</b></small></div>) : <span className="no-parts">Waiting for part details</span>}</div></td>
        <td className="wo-target-value"><strong>{item.targetQty?.toLocaleString() ?? '—'}</strong><small>units</small></td>
        <td><div className={`production-progress ${current.actual > 0 ? 'active' : ''}`}><div><strong>{current.actual.toLocaleString()} of {current.target.toLocaleString()} parts</strong><span>{current.percent}%</span></div><div className="progress-track"><i style={{ width: `${current.percent}%` }}/></div><small>{current.actual > 0 ? 'Production data received' : 'No output recorded'}</small></div></td>
        <td><div className="readiness-cell"><span className={`prep ${status.style}`}>{status.label}</span>
          {status === unavailable && <small>Planning flag unavailable</small>}
        </div></td>
      </tr> })}</tbody>
    </table></div>}
  </div>
}
