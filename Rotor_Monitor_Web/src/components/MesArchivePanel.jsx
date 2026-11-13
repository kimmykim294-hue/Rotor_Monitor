import { useState } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'

import { useApiResource } from '../hooks/useApiResource.js'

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

export default function MesArchivePanel({workOrder}) {return <MesArchiveContent key={workOrder} workOrder={workOrder}/>}
function MesArchiveContent({ workOrder }) {
  const [open,setOpen]=useState(false)
  const [scopeIndex,setScopeIndexState]=useState(0)
  const [from,setFrom]=useState(''),[to,setTo]=useState(''),[search,setSearch]=useState('')
  const [page,setPage]=useState(1),[submitted,setSubmitted]=useState(null)
  const scopeResource=useApiResource(async options=>{
    if(!open)return null
    const data=await rotorApi.mesArchiveScope(workOrder,options)
    if(!data)throw new Error('Archive scope is unavailable.')
    return data
  },[workOrder,open])
  const scope=scopeResource.data
  const selected=scope?.scopes?.[scopeIndex]
  const defaultFrom=selected?bangkokInput(selected.firstResultAt):''
  const defaultTo=selected?bangkokInput(clamp(plusMinutes(selected.firstResultAt,scope.maximumWindowMinutes),new Date(selected.firstResultAt),new Date(selected.lastResultAt))):''
  const payload=selected?{groupName:selected.groupName,lineName:selected.lineName,from:toIso(from||defaultFrom),to:toIso(to||defaultTo),page,pageSize:PAGE_SIZE,search:search.trim()||null}:null
  const searchResource=useApiResource(options=>submitted?rotorApi.mesArchiveSearch(workOrder,submitted.payload,options):Promise.resolve(null),[workOrder,submitted],0,45000)
  const result=searchResource.data
  const scopeLoading=open&&scopeResource.loading
  const loading=submitted!==null&&searchResource.loading
  const error=scopeResource.error||searchResource.error
  const loadScope=()=>{setOpen(true);if(open&&!scope)scopeResource.reload()}
  const setScopeIndex=index=>{setScopeIndexState(index);setFrom('');setTo('');setPage(1);setSubmitted(null)}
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
        <div className="mes-period-note"><strong>Available production period</strong><span>{formatDateTime(selected.firstResultAt)} – {formatDateTime(selected.lastResultAt)}</span><small>Each request is limited to {scope.maximumWindowMinutes} minutes.</small></div>
        <form className="mes-search-form" onSubmit={event=>{event.preventDefault();execute(1)}}>
          <label>Production scope<select value={scopeIndex} onChange={event=>setScopeIndex(Number(event.target.value))}>{scope.scopes.map((item,index)=><option value={index} key={item.id}>{item.groupName} / {item.stationName||'—'} / {item.lineName} · {item.machineId}</option>)}</select></label>
          <label>From<input type="datetime-local" value={from||defaultFrom} min={defaultFrom} max={bangkokInput(selected.lastResultAt)} onChange={event=>{setFrom(event.target.value);setSubmitted(null)}} required/></label>
          <label>To<input type="datetime-local" value={to||defaultTo} min={from||defaultFrom} max={bangkokInput(selected.lastResultAt)} onChange={event=>{setTo(event.target.value);setSubmitted(null)}} required/></label>
          <label>Search serial / log / operator<input value={search} onChange={event=>{setSearch(event.target.value);setSubmitted(null)}} placeholder="Optional"/></label>
          <button disabled={loading}>{loading?'Loading...':'Search MES'}</button>
        </form>
        {result && <div className="mes-results"><div className="mes-results-head"><div><strong>Archive results</strong><span>{result.total.toLocaleString()} records · MES Archive</span></div><span>Page {result.page} of {result.totalPages}</span></div>
          <div className="table-wrap"><table><thead><tr><th>Time</th><th>Group</th><th>Serial Number</th><th>Machine</th><th>Model</th><th>Output</th><th>Log ID</th></tr></thead><tbody>{result.items.map((item,index)=><tr key={item.logId||`${item.serialNumber}-${item.testAt}-${index}`}><td>{formatDateTime(item.testAt)}</td><td>{item.groupName||'—'}</td><td><strong>{item.serialNumber||'—'}</strong></td><td>{item.equipmentId||selected.machineId||'—'}</td><td>{item.model||'—'}</td><td><span className={`output ${(item.result||'').toLowerCase()}`}>{item.result||'—'}</span></td><td>{item.logId||'—'}</td></tr>)}</tbody></table>{!result.items.length&&<div className="empty-table">No MES records found in this time window.</div>}</div>
          <div className="api-pagination"><span>{result.total.toLocaleString()} total records · Page {result.page} of {result.totalPages}</span><button disabled={loading||result.page<=1} onClick={()=>execute(result.page-1)}>Previous</button><button disabled={loading||result.page>=result.totalPages} onClick={()=>execute(result.page+1)}>Next</button></div>
        </div>}
      </>}
    </div>}
  </section>
}
