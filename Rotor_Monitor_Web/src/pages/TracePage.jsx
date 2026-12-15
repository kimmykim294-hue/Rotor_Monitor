import { useEffect, useRef } from 'react'
import { usePageState } from '../hooks/usePageState.js'
import { PageTitle, Icon, LogTable } from '../components/Dashboard.jsx'
import { rotorApi, toLogRow } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'

function TracePage({system,changes,onOpenRecord}){
 const [query,setQuery]=usePageState('pages/TracePage.jsx:query', '')
 const [serialNumber,setSerialNumber]=usePageState('pages/TracePage.jsx:serialNumber', '')
 const [result,setResult]=usePageState('pages/TracePage.jsx:result', '')
 const [shift,setShift]=usePageState('pages/TracePage.jsx:shift', '')
 const [page,setPage]=usePageState('pages/TracePage.jsx:page', 1)
 const [cursors,setCursors]=usePageState('pages/TracePage.jsx:cursors', [null])
 const isLive=true
 const processType=system.processType
 const resource=useApiResource(options=>rotorApi.results({page:1,cursor:cursors[page-1],includeTotal:false,pageSize:50,serialNumber,result,shift,processType},options),[processType,page,cursors[page-1],serialNumber,result,shift])
 const reload = resource.reload
 const previousChanges = useRef(changes)
 useEffect(() => {
  if (previousChanges.current === changes) return
  previousChanges.current = changes
  if (!changes || page !== 1 || document.visibilityState !== 'visible') return
  if (changes.unknownSerial || (serialNumber ? changes.serials.has(serialNumber) : changes.serials.size > 0)) reload()
 }, [changes, page, serialNumber, reload])
 useEffect(() => {
  const resume = () => {
   if (page === 1 && document.visibilityState === 'visible') reload()
  }
  document.addEventListener('visibilitychange', resume)
  return () => document.removeEventListener('visibilitychange', resume)
 }, [page, reload])
 const rows=(resource.data?.items||[]).map(toLogRow)
 const reset=()=>{setPage(1);setCursors([null])}
 const search=event=>{event.preventDefault();reset();setSerialNumber(query.trim())}
 const next=()=>{if(!resource.data?.nextCursor)return;setCursors(current=>[...current.slice(0,page),resource.data.nextCursor]);setPage(value=>value+1)}
 return <><PageTitle system={system} title="Traceability Log" sub="Search and review every production output record"/><section className="panel full-log"><form className="log-toolbar" onSubmit={search}><label><Icon name="search" size={17}/><input value={query} onChange={event=>setQuery(event.target.value)} placeholder={isLive?'Enter exact serial number':'Search serial, work order, model...'}/></label>{isLive&&<><select value={result} onChange={event=>{setResult(event.target.value);reset()}}><option value="">All outputs</option><option>PASS</option><option>FAIL</option><option value="NG">TEST FAIL</option></select><select value={shift} onChange={event=>{setShift(event.target.value);reset()}}><option value="">All shifts</option><option>DAY</option><option>NIGHT</option><option>UNASSIGNED</option></select><button type="submit">Search</button></>}</form>{resource.error&&isLive&&<div className="api-inline-error">{resource.error}</div>}{resource.loading&&isLive?<div className="api-loading">Loading traceability records...</div>:<LogTable rows={rows} onOpenRecord={onOpenRecord}/>} {isLive&&resource.data&&<div className="api-pagination"><span>Page {page}</span><button disabled={page<=1} onClick={()=>setPage(value=>value-1)}>Previous</button><button disabled={!resource.data.hasMore} onClick={next}>Next</button></div>}</section></>
}
export default TracePage
