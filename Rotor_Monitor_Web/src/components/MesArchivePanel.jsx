import { useState } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'

import { useApiResource } from '../hooks/useApiResource.js'

const PAGE_SIZE = 20
const windowLabel = (from, to) => {
  const day = new Intl.DateTimeFormat('en-GB', { day:'2-digit', month:'short', year:'numeric', timeZone:'Asia/Bangkok' }).format(new Date(from))
  const time = value => new Intl.DateTimeFormat('en-GB', { hour:'2-digit', minute:'2-digit', hourCycle:'h23', timeZone:'Asia/Bangkok' }).format(new Date(value))
  return `${day} · ${time(from)}–${time(to)}`
}
const productionWindows = (scope, maximumWindowMinutes) => {
  if (!scope?.firstResultAt || !scope?.lastResultAt) return []
  const first = new Date(scope.firstResultAt).getTime(), last = new Date(scope.lastResultAt).getTime()
  if (!Number.isFinite(first) || !Number.isFinite(last) || last < first) return []
  if (first === last) {
    const second = Math.floor(first / 1000) * 1000
    return [{ from: new Date(second).toISOString(), to: new Date(second + 1000).toISOString() }]
  }
  const windowMs = Math.min(60, Math.max(1, maximumWindowMinutes || 60)) * 60000
  let cursor = Math.floor(first / windowMs) * windowMs
  const windows = []
  while (cursor <= last) {
    const from = Math.max(cursor, first), to = Math.min(cursor + windowMs, last)
    if (to > from) windows.push({ from:new Date(from).toISOString(), to:new Date(to).toISOString() })
    cursor += windowMs
  }
  return windows
}

export default function MesArchivePanel({workOrder}) {return <MesArchiveContent key={workOrder} workOrder={workOrder}/>}
function MesArchiveContent({ workOrder }) {
  const [open,setOpen]=useState(false)
  const [scopeIndex,setScopeIndexState]=useState(0)
  const [windowIndex,setWindowIndex]=useState(0),[search,setSearch]=useState('')
  const [page,setPage]=useState(1),[submitted,setSubmitted]=useState(null)
  const scopeResource=useApiResource(async options=>{
    if(!open)return null
    const data=await rotorApi.mesArchiveScope(workOrder,options)
    if(!data)throw new Error('Archive scope is unavailable.')
    return data
  },[workOrder,open])
  const scope=scopeResource.data
  const selected=scope?.scopes?.[scopeIndex]
  const windows=productionWindows(selected,scope?.maximumWindowMinutes)
  const selectedWindow=windows[Math.min(windowIndex,Math.max(0,windows.length-1))]
  const payload=selected&&selectedWindow?{groupName:selected.groupName,lineName:selected.lineName,from:selectedWindow.from,to:selectedWindow.to,page,pageSize:PAGE_SIZE,search:search.trim()||null}:null
  // The MES client can take up to 45 seconds before the API returns a useful timeout response.
  // Keep the browser deadline longer so it does not abort the API request and surface a 499.
  const searchResource=useApiResource(options=>submitted?rotorApi.mesArchiveSearch(workOrder,submitted.payload,options):Promise.resolve(null),[workOrder,submitted],0,60000)
  const result=searchResource.data
  const scopeLoading=open&&scopeResource.loading
  const loading=submitted!==null&&searchResource.loading
  const error=scopeResource.error||searchResource.error
  const loadScope=()=>{setOpen(true);if(open&&!scope)scopeResource.reload()}
  const setScopeIndex=index=>{setScopeIndexState(index);setWindowIndex(0);setPage(1);setSubmitted(null)}
  const selectWindow=index=>{setWindowIndex(index);setPage(1);setSubmitted(null)}
  const execute=(nextPage=page)=>{
    if(!payload)return
    setPage(nextPage)
    setSubmitted({payload:{...payload,page:nextPage},nonce:Date.now()})
  }

  return <section className="mes-archive">
    <div className="mes-archive-head"><div><small>LONG-TERM TRACEABILITY</small><h3>MES Archive Records</h3><p>Load historical serial records only when they are needed.</p></div><button onClick={loadScope} disabled={scopeLoading}>{open ? 'Archive options loaded' : 'Load records from MES Archive'}</button></div>
    {open && <div className="mes-archive-body">
      {scopeLoading && <p className="mes-state">Loading available production periods...</p>}
      {error && <div className="mes-form-error">{error}</div>}
      {scope && !scope.scopes?.length && <p className="mes-state">No permanent production scope is available for this work order.</p>}
      {selected && <>
        <div className="mes-period-note"><strong>{selected.timeSource === 'MES_SENT'
          ? 'MES sent period' : 'Available production period (legacy fallback)'}</strong>
          <span>{formatDateTime(selected.firstResultAt)} – {formatDateTime(selected.lastResultAt)}</span>
          <small>{selected.timeSource === 'MES_SENT' ? 'Search uses the time MES confirmed the send.' : 'MES sent time is unavailable for these legacy records.'} Each request is limited to {scope.maximumWindowMinutes} minutes.</small></div>
        <form className="mes-search-form" onSubmit={event=>{event.preventDefault();execute(1)}}>
          <label>Production scope<select value={scopeIndex} onChange={event=>setScopeIndex(Number(event.target.value))}>{scope.scopes.map((item,index)=><option value={index} key={item.id}>{item.groupName} / {item.stationName||'—'} / {item.lineName} · {item.machineName||item.machineId}</option>)}</select></label>
          <label>Production time<select value={windowIndex} onChange={event=>selectWindow(Number(event.target.value))}>{windows.map((item,index)=><option value={index} key={item.from}>{windowLabel(item.from,item.to)}</option>)}</select></label>
          <label>Search serial / log / operator<input value={search} onChange={event=>{setSearch(event.target.value);setSubmitted(null)}} placeholder="Optional"/></label>
          <button disabled={loading}>{loading?'Searching MES...':'Search MES'}</button>
        </form>
        {result && <div className="mes-results"><div className="mes-results-head"><div><strong>Archive results</strong><span>{result.total.toLocaleString()} records · MES Archive</span></div><span>Page {result.page} of {result.totalPages}</span></div>
          <div className="table-wrap"><table><thead><tr><th>Time</th><th>Group</th><th>Serial Number</th><th>Machine</th><th>Model</th><th>Output</th><th>Log ID</th></tr></thead><tbody>{result.items.map((item,index)=><tr key={item.logId||`${item.serialNumber}-${item.testAt}-${index}`}><td>{formatDateTime(item.testAt)}</td><td>{item.groupName||'—'}</td><td><strong>{item.serialNumber||'—'}</strong></td><td>{item.equipmentId||selected.machineId||'—'}</td><td>{item.model||'—'}</td><td><span className={`output ${(item.result||'').toLowerCase()}`}>{item.result||'—'}</span></td><td>{item.logId||'—'}</td></tr>)}</tbody></table>{!result.items.length&&<div className="empty-table">No MES records found in this time window.</div>}</div>
          <div className="api-pagination"><span>{result.total.toLocaleString()} total records · Page {result.page} of {result.totalPages}</span><button disabled={loading||result.page<=1} onClick={()=>execute(result.page-1)}>Previous</button><button disabled={loading||result.page>=result.totalPages} onClick={()=>execute(result.page+1)}>Next</button></div>
        </div>}
      </>}
    </div>}
  </section>
}
