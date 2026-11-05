import { useMemo, useState } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'

const PAGE_SIZE = 20
const bangkokInput = value => {
  if (!value) return ''
  const parts = new Intl.DateTimeFormat('sv-SE', { year:'numeric', month:'2-digit', day:'2-digit', hour:'2-digit', minute:'2-digit', hourCycle:'h23', timeZone:'Asia/Bangkok' })
    .formatToParts(new Date(value)).reduce((all, item) => ({ ...all, [item.type]:item.value }), {})
  return `${parts.year}-${parts.month}-${parts.day}T${parts.hour}:${parts.minute}`
}
const toIso = value => value ? new Date(`${value.length === 16 ? `${value}:00` : value}+07:00`).toISOString() : null
const plusMinutes = (value, minutes) => new Date(new Date(value).getTime() + minutes * 60000).toISOString()
const clamp = (value, min, max) => new Date(Math.min(max.getTime(), Math.max(min.getTime(), new Date(value).getTime()))).toISOString()

export default function MesArchivePanel({ workOrder }) {
  const [open, setOpen] = useState(false)
  const [scope, setScope] = useState(null)
  const [scopeLoading, setScopeLoading] = useState(false)
  const [scopeIndex, setScopeIndexState] = useState(0)
  const [from, setFrom] = useState(''), [to, setTo] = useState(''), [search, setSearch] = useState('')
  const [page, setPage] = useState(1), [result, setResult] = useState(null)
  const [loading, setLoading] = useState(false), [error, setError] = useState('')
  const selected = scope?.scopes?.[scopeIndex]

  const setDefaultWindow = (item, data) => {
    setFrom(bangkokInput(item.firstResultAt))
    setTo(bangkokInput(clamp(plusMinutes(item.firstResultAt, data.maximumWindowMinutes), new Date(item.firstResultAt), new Date(item.lastResultAt))))
  }
  const setScopeIndex = index => {
    setScopeIndexState(index); setDefaultWindow(scope.scopes[index], scope); setPage(1); setResult(null)
  }
  const loadScope = async () => {
    setOpen(true)
    if (scope) return
    setScopeLoading(true); setError('')
    try {
      const data = await rotorApi.mesArchiveScope(workOrder)
      setScope(data)
      if (data.scopes?.length) setDefaultWindow(data.scopes[0], data)
    } catch (reason) { setError(reason.message) }
    finally { setScopeLoading(false) }
  }
  const payload = useMemo(() => selected ? { groupName:selected.groupName, lineName:selected.lineName, from:toIso(from), to:toIso(to), page, pageSize:PAGE_SIZE, search:search.trim() || null } : null, [selected, from, to, page, search])
  const execute = async (nextPage = page) => {
    if (!payload) return
    setLoading(true); setError('')
    try {
      const data = await rotorApi.mesArchiveSearch(workOrder, { ...payload, page:nextPage })
      setResult(data); setPage(nextPage)
    } catch (reason) { setError(reason.message) }
    finally { setLoading(false) }
  }

  return <section className="mes-archive">
    <div className="mes-archive-head"><div><small>LONG-TERM TRACEABILITY</small><h3>MES Archive Records</h3><p>Load historical serial records only when they are needed.</p></div><button onClick={loadScope}>{open ? 'Archive options loaded' : 'Load records from MES Archive'}</button></div>
    {open && <div className="mes-archive-body">
      {scopeLoading && <p className="mes-state">Loading available production periods...</p>}
      {error && <div className="mes-form-error">{error}</div>}
      {scope && !scope.scopes?.length && <p className="mes-state">No permanent production scope is available for this work order.</p>}
      {selected && <>
        <div className="mes-period-note"><strong>Available production period</strong><span>{formatDateTime(selected.firstResultAt)} – {formatDateTime(selected.lastResultAt)}</span><small>Each request is limited to {scope.maximumWindowMinutes} minutes.</small></div>
        <form className="mes-search-form" onSubmit={event => { event.preventDefault(); setPage(1); execute(1) }}>
          <label>Production scope<select value={scopeIndex} onChange={event => setScopeIndex(Number(event.target.value))}>{scope.scopes.map((item, index) => <option value={index} key={item.id}>{item.groupName} / {item.stationName || '—'} / {item.lineName} · {item.machineId}</option>)}</select></label>
          <label>From<input type="datetime-local" value={from} min={bangkokInput(selected.firstResultAt)} max={bangkokInput(selected.lastResultAt)} onChange={event => setFrom(event.target.value)} required /></label>
          <label>To<input type="datetime-local" value={to} min={from} max={bangkokInput(selected.lastResultAt)} onChange={event => setTo(event.target.value)} required /></label>
          <label>Search serial / log / operator<input value={search} onChange={event => setSearch(event.target.value)} placeholder="Optional" /></label>
          <button disabled={loading}>{loading ? 'Loading...' : 'Search MES'}</button>
        </form>
        {result && <div className="mes-results"><div className="mes-results-head"><div><strong>Archive results</strong><span>{result.total.toLocaleString()} records · MES Archive</span></div><span>Page {result.page} of {result.totalPages}</span></div><div className="table-wrap"><table><thead><tr><th>Time</th><th>Operator ID</th><th>Serial Number</th><th>Machine</th><th>Model</th><th>Output</th><th>Log ID</th></tr></thead><tbody>{result.items.map((item, index) => <tr key={item.logId || `${item.serialNumber}-${item.testAt}-${index}`}><td>{formatDateTime(item.testAt)}</td><td>{item.operatorId || '—'}</td><td><strong>{item.serialNumber || '—'}</strong></td><td>{item.equipmentId || selected.machineId || '—'}</td><td>{item.model || '—'}</td><td><span className={`output ${(item.result || '').toLowerCase()}`}>{item.result || '—'}</span></td><td>{item.logId || '—'}</td></tr>)}</tbody></table>{!result.items.length && <div className="empty-table">No MES records found in this time window.</div>}</div><div className="api-pagination"><span>{result.total.toLocaleString()} total records · Page {result.page} of {result.totalPages}</span><button disabled={loading || result.page <= 1} onClick={() => execute(result.page - 1)}>Previous</button><button disabled={loading || result.page >= result.totalPages} onClick={() => execute(result.page + 1)}>Next</button></div></div>}
      </>}
    </div>}
  </section>
}
