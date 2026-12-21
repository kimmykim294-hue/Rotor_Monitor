import { useRef, useState } from 'react'
import { rotorApi, formatDateTime } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import './MesRouteHistory.css'

const tabs = { timeline:'Execution Timeline', summary:'Delivery Summary', history:'Route History' }
const processName = code => code === 1 ? 'ACTIVE_BALANCE' : 'AUTO_INSERT_MAGNET_RUBBER'
const label = name => name?.replaceAll('_',' ').toLowerCase() || ''
const fields = ['sent','queued','waiting','failed','other']
const fmt = value => value.toLocaleString('en-US')
const date = value => value ? formatDateTime(value) : '\u2014'

function Feedback({ resource }) {
  if (resource.error) return <p role="alert">Could not load MES route data. <button onClick={resource.reload}>Retry</button></p>
  if (resource.loading && !resource.data) return <p role="status">Loading...</p>
  return null
}

export default function MesRouteHistory({refresh}) {
  const params = new URLSearchParams(location.search)
  const [wo, setWo] = useState(params.get('trace') || '')
  const [page,setPage] = useState(1)
  const [search,setSearch] = useState('')
  const [status,setStatus] = useState('')
  function back() {
    if (params.has('trace')) navigate('/system-jobs?trace=')
    setWo('')
  }
  return <section className="jobs-panel route-trace">
    {wo ? <Trace {...{wo,refresh,back,params}}/> : <>
      <div className="rt-bar"><h2>MES Route History</h2>
        <form onSubmit={e => {
          e.preventDefault()
          setSearch(e.target.elements.search.value.trim())
          setPage(1)
        }}>
          <input name="search" aria-label="Work order or model" defaultValue={search} maxLength={100} placeholder="Work order or model"/>
          <select value={status} aria-label="Route status" onChange={e=>{setStatus(e.target.value);setPage(1)}}>
            <option value="">All statuses</option>
            {['Verified','Partial','Pending','Needs review'].map(s=><option key={s}>{s}</option>)}
          </select><button>Search</button>
        </form>
      </div>
      <Orders {...{page,setPage,search,status,setWo,refresh}}/>
    </>}
  </section>
}

function Orders({page,setPage,search,status,setWo,refresh}) {
  const resource = useApiResource(options=>rotorApi.mesRoutes({search,status,page},options),[search,status,page],refresh)
  const {data} = resource
  return <>
    <Feedback resource={resource}/>
    {!data && !resource.loading && !resource.error && <p>Route data unavailable. Check the API version.</p>}
    {data && <><div className="jobs-table"><table><thead><tr>
      <th>Plan created</th><th>Work order</th><th>Model</th><th>Parts</th><th>Verified groups</th><th>Route status</th><th/>
    </tr></thead><tbody>
      {data.items.map(row=><tr key={row.workOrder}>
        <td>{date(row.createdAt)}</td><td><strong>{row.workOrder}</strong></td><td>{row.model}</td><td>{row.parts}</td>
        <td>{row.groups || '\u2014'}</td><td><span className="rt-state" data-state={row.status}>{row.status}</span></td>
        <td><button onClick={()=>setWo(row.workOrder)}>View Trace &rarr;</button></td>
      </tr>)}
    </tbody></table></div>
    {!data.items.length && <p>No matching delivery plans.</p>}
    <div className="rt-nav"><button disabled={page===1} onClick={()=>setPage(page-1)}>Previous</button>
      Page {page}<button disabled={!data.hasNext} onClick={()=>setPage(page+1)}>Next</button></div></>}
  </>
}

function Trace({wo,refresh,back,params}) {
  const [tab,setTab] = useState('timeline')
  const [scope,setScope] = useState(null)
  const [pages,setPages] = useState([])
  const before = pages.at(-1)
  // Keep only this WO's latest page per tab until the next polling tick or manual refresh.
  const cache = useRef(new Map())
  const resource = useApiResource(async options=>{
    const key = JSON.stringify([wo,scope,before,refresh])
    const previous = cache.current.get(tab)
    if (previous?.key === key && Date.now() < previous.expires) return previous.data
    const data = await rotorApi.routeTrace(wo,tab,{planId:scope || undefined,before},options)
    if (data && !options.signal?.aborted) cache.current.set(tab,{key,data,expires:Date.now()+30000})
    return data
  },
    [wo,tab,scope,before],refresh)
  const {data} = resource
  const plans = data?.plans || []
  const matching = plans.filter(p=>p.part===params.get('part') && (!params.get('process') || processName(p.process)===params.get('process')))
  const selected = scope ?? (matching.length===1 ? matching[0].id : '')
  const active = plans.find(p=>p.id===selected)
  return <>
    <div className="rt-bar"><button onClick={back}>&larr; All work orders</button><h2>WO {wo}</h2></div>
    <nav className="sj-nav">{Object.entries(tabs).map(([key,name])=><button key={key}
      aria-current={key===tab?'page':undefined} onClick={()=>{setPages([]);setTab(key)}}>{name}</button>)}</nav>
    <Feedback resource={resource}/>
    {!data && !resource.loading && !resource.error && <p>Route data unavailable. Check the API version.</p>}
    {data && (tab==='summary' ? <Summary rows={data}/> : <>
      <div className="rt-bar">
        <select aria-label="Part, process and line" value={selected} onChange={e=>{setPages([]);setScope(Number(e.target.value)||'')}}>
          <option value="">All parts and processes</option>
          {plans.map(p=><option key={p.id} value={p.id}>{p.part} &middot; {label(processName(p.process))} &middot; {p.line}</option>)}
        </select>
        {active && <span>Verified groups <strong>{active.groups || '\u2014'}</strong> &middot; Part target {fmt(active.target)}</span>}
      </div>
      {scope===null && params.get('part') && !active && <p>No unique plan matches this part. Showing all plans.</p>}
      <Events plans={plans} items={data.items.filter(e=>!selected || e.planId===selected)} history={tab==='history'}/>
      {(data.hasNext || before) && <div className="rt-nav">
        <button disabled={!data.hasNext} onClick={()=>setPages([...pages,data.items.at(-1).id])}>Older</button>
        <button disabled={!before} onClick={()=>setPages(pages.slice(0,-1))}>Newer</button>
      </div>}
    </>)}
  </>
}

function Events({plans,items,history}) {
  if (!items.length) return <p>No events recorded for this selection. Earlier orders may only have delivery totals.</p>
  return <ol className="rt-events">{(history?items:[...items].reverse()).map(e=>{
    const plan = plans.find(p=>p.id===e.planId)
    const d = JSON.parse(e.details)
    return <li key={e.id} data-status={e.status}>
      <time>{date(e.at)}</time>
      <div><strong>{label(e.kind)}</strong> {d.source && <span className="rt-state">{label(d.source)}</span>}
        <small>{[plan.part,label(processName(plan.process)),plan.line,e.machine,e.serial].filter(Boolean).join(' \u00b7 ')}</small>
        {e.group && <div>{e.group} / {e.station}</div>}
        {d.previousStation && <div>Previously {d.previousGroup} / {d.previousStation}</div>}
        {d.previous?.map((r,i)=><div key={i}>Previous profile &middot; {r.group} / {r.station}</div>)}
        {d.groups?.map(r=><div key={r.group}>{r.group} &middot; {d.metric} {r.quantity ?? '\u2014'}</div>)}
        {e.kind==='TRIAL_RESPONSE' && d.yieldBefore!=null && <span>Baseline {d.yieldBefore} / </span>}
        {d.httpStatus && <span>HTTP {d.httpStatus} &middot; </span>}
        {e.kind==='YIELD_CHECK' && <span>{d.metric} {d.yieldBefore ?? '\u2014'} &rarr; {d.yieldAfter ?? '\u2014'} &middot; </span>}
        {d.reason && label(d.reason)}
        {Object.keys(d).length>0 && <details><summary>Recorded details</summary><pre>{JSON.stringify(d,null,2)}</pre></details>}
      </div>
    </li>
  })}</ol>
}

function Summary({rows}) {
  if (!rows.length) return <p>No MES delivery records for this work order.</p>
  return <>
    <div className="rt-stats">{fields.map(k=><div key={k}>{k}<strong>{fmt(rows.reduce((total,r)=>total+r[k],0))}</strong></div>)}</div>
    <div className="jobs-table"><table><thead><tr><th>Part / process</th><th>Verified groups</th><th>Part target</th>{fields.map(k=><th key={k}>{k}</th>)}
      <th>Last sent</th><th>Hold / next check</th></tr></thead>
      <tbody>{rows.map(r=><tr key={JSON.stringify([r.part,r.process])}><td><strong>{r.part || '\u2014'}</strong><small>{label(r.process)}</small></td>
        <td>{r.groups || '\u2014'}</td><td>{r.target ? fmt(r.target) : '\u2014'}</td>
        {fields.map(k=><td key={k}>{fmt(r[k])}</td>)}<td>{date(r.lastSent)}</td>
        <td>{label(r.hold) || '\u2014'}{r.nextRetry && <small>{date(r.nextRetry)}</small>}</td></tr>)}</tbody>
    </table></div>
    <p>All parts &middot; Other includes full, closed, recovered and manually cleared items. NG results are excluded.</p>
  </>
}
