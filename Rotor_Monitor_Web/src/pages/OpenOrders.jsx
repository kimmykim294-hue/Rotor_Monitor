import WorkOrderLink from '../components/WorkOrderLink.jsx'
import { useEffect, useRef, useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import RunningPart from './RunningPart.jsx'
import './OpenOrders.css'

const filters = { all:'Open WO', running:'Running', idle:'Idle', offline:'Offline' }
const dateFormat = new Intl.DateTimeFormat('en-GB',{timeZone:'Asia/Bangkok',day:'2-digit',month:'short',year:'numeric',hour:'2-digit',minute:'2-digit'})

function LastResult({value,asOf,minutes}) {
  if (!value) return <span>ไม่มีเวลารับผล</span>
  const age = (Date.parse(asOf)-Date.parse(value))/60000
  if (!Number.isFinite(age) || age < 0) return <span role="status">เวลารับผลไม่ถูกต้อง</span>
  const label = age<1 ? 'เมื่อสักครู่' : age<60 ? Math.floor(age)+' นาทีที่แล้ว' :
    age<1440 ? Math.floor(age/60)+' ชม. ที่แล้ว' : Math.floor(age/1440)+' วันที่แล้ว'
  return <time dateTime={value} data-age={age>=480?'late':age>=minutes?'wait':'fresh'}>
    {label}{age>=1440 && ' · Stale'}<small>{dateFormat.format(new Date(value))}</small>
  </time>
}

function Machines({processType,workOrder,minutes}) {
  const {data,error,reload} = useApiResource(opts=>rotorApi.openOrders({processType,workOrder},opts),[processType,workOrder])
  if(error) return <button onClick={reload}>โหลดเครื่องอีกครั้ง</button>
  if(!data) return <p role="status">กำลังโหลดเครื่อง…</p>
  if(data.closed) return <p>งานนี้ปิดแล้ว กรุณารีเฟรชรายการ</p>
  if(!data.machines.length) return <p>ไม่มีเครื่องออนไลน์ที่ผูกกับงานนี้</p>
  return <div className="oo-machines">{data.machines.map(m=><div key={m.machineId}>
    <span><strong>{m.machineId}</strong>{m.machineName!==m.machineId && <small>{m.machineName}</small>}</span>
    <span>{m.status}</span><span>{m.passQty.toLocaleString()} PASS</span>
    <LastResult value={m.lastResultAt} asOf={data.asOf} minutes={minutes}/>
  </div>)}</div>
}

function CloseOrder({item,processType,onDone}) {
  const dialog=useRef(null)
  const sending=useRef(false)
  const [busy,setBusy]=useState(false)
  const [error,setError]=useState('')
  const [note,setNote]=useState('')
  async function submit(event) {
    event.preventDefault()
    if(sending.current || note.trim().length<8) return
    sending.current=true
    setBusy(true)
    setError('')
    try {
      const result=await rotorApi.closeWorkOrderProcess(item.workOrder,{
        processType,expectedUpdatedAt:item.updatedAt,note:note.trim()
      })
      if(!result) throw new Error('ไม่พบงาน กรุณารีเฟรชรายการ')
      dialog.current?.close()
      onDone(result)
    } catch(err) {
      setError(err.message)
    } finally {
      sending.current=false
      setBusy(false)
    }
  }
  return <>
    <button className="oo-close-action" disabled={item.activity!=='offline' || !item.updatedAt}
      title="ปิดได้เมื่อไม่มีเครื่องออนไลน์" onClick={()=>dialog.current.showModal()}>Close WO</button>
    <dialog ref={dialog} className="oo-confirm" aria-label="ยืนยันปิด WO"
      onCancel={e=>{if(sending.current)e.preventDefault()}} onClose={e=>{e.stopPropagation();setError('');setNote('')}}>
      <form onSubmit={submit}>
        <small>{processType.replaceAll('_',' ')}</small>
        <h3>ปิด WO <WorkOrderLink value={item.workOrder}/>?</h3>
        <div>{item.model} · PASS {item.actualQty.toLocaleString()} · WO target {item.targetQty.toLocaleString()}</div>
        {item.parts.map(p=><div key={p.partNo}>{p.partNo} · {p.passQty.toLocaleString()} / {p.targetQty?.toLocaleString() ?? '—'} pcs</div>)}
        <p>ปิดเฉพาะ Process นี้ ยกเลิกคิวและการส่งซ้ำไป MES รวมถึงรายการที่ส่งไม่สำเร็จ
          ระบบจะเริ่มบีบอัดเมื่อปิดครบ 2 เดือน ดูรายละเอียดแบบอ่านอย่างเดียวใน WO Yield ได้จนครบ 1 ปีนับจากวันปิด การปิดนี้ย้อนกลับไม่ได้</p>
        <label>เหตุผลในการปิดงาน (8–1,000 ตัวอักษร)
          <textarea required minLength={8} maxLength={1000} value={note} disabled={busy}
            onChange={event=>setNote(event.target.value)} rows={3}/>
        </label>
        {error && <div role="alert">{error}</div>}
        <div className="oo-confirm-actions">
          <button type="button" disabled={busy} onClick={()=>dialog.current.close()}>ยกเลิก</button>
          <button type="submit" disabled={busy || note.trim().length<8}>{busy?'กำลังปิด…':'ยืนยันปิด WO'}</button>
        </div>
      </form>
    </dialog>
  </>
}

export default function OpenOrders({canCloseOrders,processType,minutes,initialOrder,onClose}) {
  const [notice,setNotice]=useState('')
  function closed(result) {
    setNotice(<>ปิด WO <WorkOrderLink value={result.workOrder}/> แล้ว · ยกเลิกรายการ MES {result.cancelled} รายการ · ครบกำหนด Retention {dateFormat.format(new Date(result.retentionDueAt))}</>)
    setExpanded(null)
    setRevision(n=>n+1)
  }
  const [text,setText]=useState(initialOrder || '')
  const [query,setQuery]=useState({search:initialOrder || '',page:1,status:'all'})
  const [expanded,setExpanded]=useState(initialOrder)
  const [revision,setRevision]=useState(0)
  const {page,status,search}=query
  const {data,error,loading,reload}=useApiResource(
    opts=>rotorApi.openOrders({processType,...query},opts),[processType,search,status,page,revision])
  useEffect(()=>{
    if(text.trim()===search) return
    const timer=setTimeout(()=>{
      setExpanded(null)
      setQuery(q=>({...q,search:text.trim(),page:1}))
    },350)
    return ()=>clearTimeout(timer)
  },[text,search])
  const change=patch=>{
    setExpanded(null)
    setQuery(q=>({...q,page:1,...patch}))
  }
  return <>
    <div className="oo-title">
      <div><small>{processType.replaceAll('_',' ')}</small><h2>Open Work Orders</h2></div>
      <button type="button" onClick={onClose} aria-label="ปิด">×</button>
    </div>
    <div className="oo-controls">
      <div className="oo-filters">{Object.entries(filters).map(([key,label])=>
        <button key={key} aria-pressed={status===key} onClick={()=>change({status:key})}>
          {label} <b>{data?.[key==='all'?'total':key]??'—'}</b>
        </button>)}</div>
      <div className="oo-search">
        <input type="search" aria-label="ค้นหางาน" placeholder="WO, Model, Part No. หรือ Machine ID" value={text} maxLength={100} onChange={e=>setText(e.target.value)}/>
        <button disabled={loading} onClick={()=>setRevision(n=>n+1)}>↻ Refresh</button>
      </div>
    </div>
    {notice && <div className="oo-notice" role="status">{notice}</div>}
    <div className="oo-list" key={JSON.stringify(query)} aria-busy={loading}>
      {loading ? <p role="status">กำลังโหลดรายการ…</p> : error || !data ? <button onClick={reload}>โหลดอีกครั้ง</button> :
        !data.items.length ? <p>ไม่พบงานที่ตรงกับเงื่อนไข</p> : <>
          <div className="oo-columns"><span>WO / Model</span><span>Progress · PASS</span><span>Online machines</span><span>Last received</span></div>
          {data.items.map(item=>{
            const open=expanded===item.workOrder
            return <div className="oo-entry" key={item.workOrder}>
              <button className="oo-columns" aria-expanded={open} onClick={()=>setExpanded(open?null:item.workOrder)}>
                <span><strong><WorkOrderLink value={item.workOrder}/></strong><small>{item.model}</small></span>
                <span className="wo-parts">{item.parts.length ? item.parts.map(part=><RunningPart key={part.partNo} part={part}/>) : <span>{item.actualQty.toLocaleString()} PASS · รอข้อมูล Part</span>}</span>
                <span><b data-state={item.activity}>{filters[item.activity]}</b> · {item.onlineCount} M/C
                  <small>{item.machineIds.slice(0,3).join(', ')}{item.onlineCount>3 && ' +'+(item.onlineCount-3)}</small>
                </span>
                <LastResult value={item.lastResultAt} asOf={data.asOf} minutes={minutes}/>
                <span aria-hidden="true">{open?'−':'+'}</span>
              </button>
              {open && <div className="oo-detail">
                <div>WO target <strong>{item.targetQty.toLocaleString()}</strong> · Running {item.machineCount} / {item.onlineCount} M/C
                  <button onClick={()=>{onClose();navigate('/wo-yield?workOrder='+encodeURIComponent(item.workOrder))}}>WO Yield →</button>
                  {canCloseOrders && <CloseOrder item={item} processType={processType} onDone={closed}/>}
                </div>
                <Machines processType={processType} workOrder={item.workOrder} minutes={minutes}/>
              </div>}
            </div>
          })}
        </>}
    </div>
    {data && <div className="oo-footer"><small>อัปเดต {dateFormat.format(new Date(data.asOf))} · เวลาไทย</small>
      <button disabled={data.page<=1} onClick={()=>change({page:data.page-1})}>ก่อนหน้า</button>
      {data.page} / {data.pages}
      <button disabled={data.page>=data.pages} onClick={()=>change({page:data.page+1})}>ถัดไป</button>
    </div>}
  </>
}
