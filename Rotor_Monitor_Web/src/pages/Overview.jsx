import WorkOrderLink from '../components/WorkOrderLink.jsx'
import RunningPart from './RunningPart.jsx'
import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import './OverviewPeriod.css'
import OverviewDatePicker from './OverviewDatePicker.jsx'
import { MachineDurationPanel } from '../components/MachineStatusDuration.jsx'
import { Icon, RecentLogs } from '../components/Dashboard.jsx'
import ProductionChart from './OverviewProductionChart.jsx'
import { rotorApi, toLogRow } from '../api/rotorApi.js'
import { navigate } from '../useRoute.js'
import { startDurationRefresh } from '../utils/durationRefresh.js'
import { summarizeAlarmReason } from '../utils/machineStatus.js'
import OperatorRanking from '../components/OperatorRanking.jsx'
import '../components/OperatorRankingMock.css'

const machineStatuses=['Online','Offline','Idle','Maintenance','CALCULATE','Alarm']
const statusColors={Online:'#16865f',Offline:'#8995a5',Idle:'#3b82f6',Maintenance:'#e79a34',CALCULATE:'#8b5cf6',Alarm:'#d14343'}

function FleetStatusChart({ machines, summary, live }) {
 const counts = summary
   ? { Online: summary.online, Offline: summary.offline, Idle: summary.idle, Maintenance: summary.maintenance, CALCULATE: summary.calculate, Alarm: summary.alarm }
   : Object.fromEntries(machineStatuses.map(status => [status, machines.filter(machine => machine.status === status).length]))
 const total = summary?.total ?? machines.length
 const percentage = status => total ? Math.min(100, (counts[status] ?? 0) / total * 100) : 0

 return <article className="visual-panel fleet-chart">
   <div className="visual-heading">
     <div><h2>Machine Status</h2><p>Latest machine state</p></div>
     <span className="chart-live"><i/>{live ? 'LIVE' : 'SNAPSHOT'}</span>
   </div>
   <div className="fleet-status-layout">
     <div>
       <dl className="fleet-status-list">
         {machineStatuses.map(status => <div key={status}>
           <dt><i style={{ background: statusColors[status] }}/>{status}</dt>
           <dd>{(counts[status] ?? 0).toLocaleString()}</dd>
         </div>)}
       </dl>
       <div className="fleet-status-total"><strong>{total.toLocaleString()}</strong> Total machines</div>
     </div>
     <div className="fleet-status-gauge">
       <div className="fleet-status-rings">
         {['Online', 'Offline', 'Idle'].map((status, index) => <i key={status} aria-hidden="true" style={{
           '--ring-inset': `${index * 11}%`,
           '--ring-color': statusColors[status],
           '--ring-value': `${percentage(status)}%`,
         }}/>)}
         <div className="fleet-status-center"><strong>{total ? `${Math.round(percentage('Online'))}%` : '—'}</strong><small>Online</small></div>
       </div>
       <span>Online / Offline / Idle</span>
     </div>
   </div>
 </article>
}

function OutputByMachineChart({ machines, openMachine, days, periodLabel }) {
 const max = Math.max(...machines.map(machine => machine.output), 1)
 const period = periodLabel ?? (days === 1 ? 'Today' : `Last ${days} days`)

 return <article className="visual-panel machine-output-card">
   <div className="visual-heading">
     <div className="machine-output-heading">
       <span aria-hidden="true"><Icon name="bolt"/></span>
       <div><h2>Machine Output Ranking</h2><p>{period} · Latest PASS pieces</p></div>
     </div>
   </div>
   {machines.length === 0 ? <div className="work-order-empty">No PASS output in this period.</div> : <>
     <div className="machine-output-columns" aria-hidden="true"><span>Machine</span><span>PASS output</span></div>
     <ol className="machine-output-list">
       {machines.map((machine, index) => <li key={machine.machineId}>
         <button type="button" onClick={() => openMachine(machine.machineId)}>
           <span className="machine-output-position">{String(index + 1).padStart(2, '0')}</span>
           <span className="machine-output-icon" aria-hidden="true"><Icon name={index === 0 ? 'bolt' : 'machine'} size={15}/></span>
           <span className="machine-output-name"><strong>{machine.machineName}</strong><small>{machine.machineId}</small></span>
           <span className="machine-output-value"><strong>{machine.output.toLocaleString()}</strong><small>pcs</small></span>
           <span className="machine-output-arrow" aria-hidden="true"><Icon name="chev" size={14}/></span>
           <span className="machine-output-meter" aria-hidden="true"><i style={{ width: `${machine.output / max * 100}%` }}/></span>
         </button>
       </li>)}
     </ol>
   </>}
 </article>
}

const OpenOrders = lazy(()=>import('./OpenOrders.jsx'))

function RunningWorkOrdersChart({canCloseOrders,items=[],windowMinutes=30,processType,total,running}){
 const dialog=useRef(null)
 const [view,setView]=useState(null)
 function show(workOrder=null){
   setView({workOrder})
   dialog.current.showModal()
 }
 return <article className="visual-panel output-bars work-order-bars">
   <div className="visual-heading"><div><h2>Running Work Orders</h2>
     <p>Last {windowMinutes} min · Latest output first · PASS by part</p>
   </div><div className="wo-actions">
     <span>{running??items.length} Running · {total??items.length} Open</span>
     <button type="button" onClick={()=>show()}>View all →</button>
   </div></div>
   <dialog className="open-orders" ref={dialog} aria-label="Open Work Orders" onClose={()=>setView(null)}>
     {view && <Suspense fallback={<button onClick={()=>dialog.current.close()}>กำลังโหลด… ×</button>}>
       <OpenOrders canCloseOrders={canCloseOrders} processType={processType} minutes={windowMinutes} initialOrder={view.workOrder} onClose={()=>dialog.current.close()}/>
     </Suspense>}
   </dialog>
   {items.length===0?<div className="work-order-empty">No machines running open orders.</div>:
    <div className="running-orders" role="region" aria-label="Running work order list">
     {items.map(item=><div className="wo-row" key={item.workOrder}><button type="button" className="wo-identity" onClick={()=>navigate(`/wo-yield?workOrder=${encodeURIComponent(item.workOrder)}`)}>
       <strong><WorkOrderLink value={item.workOrder}/></strong><small>{item.model||'Model not supplied'}</small></button>
       <span className="wo-totals">
         <span>WO target <strong>{item.targetQty>0?item.targetQty.toLocaleString():'—'}</strong></span>
       </span>
       <span className="wo-parts">
         {item.parts?.length?item.parts.map(part=><RunningPart key={part.partNo} part={part}/>):<small>Part targets unavailable</small>}
       </span>
       <button type="button" className="wo-machine" title={item.machineIds?.join(', ')} onClick={()=>show(item.workOrder)}><strong>{item.machineCount} M/C</strong></button>
     </div>)}
    </div>}
 </article>
}
export function LatestMachineStatus({openMachine,openAllMachines,days=1,processType='ACTIVE_BALANCE'}){
 const [view,setView]=useState('attention')
 const [page,setPage]=useState(0)
 const [resource,setResource]=useState({data:null,key:'',error:''})
 const key=`${processType}:${days}:${view}:${page}`
 useEffect(()=>startDurationRefresh({
  document,
  load:signal=>rotorApi.machineDurations({days,processType,view,page:page+1},{signal}),
  onData:data=>{
   if(page>0&&page*5>=data.total){setPage(Math.max(0,Math.ceil(data.total/5)-1));return}
   setResource({data,key,error:''})
  },
  onError:error=>setResource(previous=>({data:previous.key===key?previous.data:null,key,error}))
 }),[days,processType,view,page,key])

 const data=resource.key===key?resource.data:null
 const loading=resource.key!==key
 return <MachineDurationPanel data={data} loading={loading} error={resource.key===key?resource.error:''} days={days} view={view} page={page} onView={value=>{setView(value);setPage(0)}} onPage={setPage} openMachine={openMachine} openAllMachines={openAllMachines}/>
}

function Overview({canCloseOrders,system,systemKey,machines,overview,live=false,outputSeries,recentResults,loading,error,openMachine,openRecord,days=1,onDaysChange,selectedDate,onDateChange}){
 const statusSummary=overview?.machineStatus
 const running=statusSummary?.online??machines.filter(m=>m.status==='Online').length
 const offline=statusSummary?.offline??machines.filter(m=>m.status==='Offline').length
 const idle=statusSummary?.idle??machines.filter(m=>m.status==='Idle').length
 const maintenance=statusSummary?.maintenance??machines.filter(m=>m.status==='Maintenance').length
 const attention=machines.filter(m=>m.status==='Alarm')
 const alarmCount=statusSummary?.alarm??attention.length
 const machineTotal=statusSummary?.total??machines.length
 const passRate=overview?.production?.yieldPercent??0
 const averageCycle=overview?.production?.averageCycleTimeSeconds??null
 const recentRows=(recentResults||[]).map(toLogRow)
 const periodLabel = selectedDate
   ? new Intl.DateTimeFormat('th-TH-u-ca-gregory', { dateStyle: 'medium', timeZone: 'UTC' }).format(new Date(selectedDate))
   : days === 1 ? 'Today' : 'Last ' + days + ' days'
 const today = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Bangkok' }).format(new Date())
 const toolbar = <section className="overview-hero">
   <div className="overview-hero-title">
     <span className="overview-hero-context">Production overview</span>
     <h1>{system.name}</h1>
     <span className="overview-hero-mode">{selectedDate ? 'Historical production' : live ? 'Live dashboard' : 'Production snapshot'}</span>
   </div>
   <div className="overview-period overview-date-toolbar">
    <div className="overview-date-heading">
     <span className="overview-calendar-icon" aria-hidden="true"><Icon name="calendar" size={20}/></span>
     <div><strong>Production period</strong><p>{periodLabel} · เวลาโรงงาน (UTC+7)</p></div>
   </div>
   <div className="overview-date-controls">
     <div className="overview-presets" role="group" aria-label="ช่วงการผลิต">
       {[[1,'วันนี้'],[7,'7 วัน'],[30,'30 วัน']].map(([value,label]) => <button type="button" key={value} aria-pressed={!selectedDate && days === value} onClick={() => onDaysChange(value)}>{label}</button>)}
     </div>
     <OverviewDatePicker value={selectedDate} today={today} onChange={onDateChange}/>
   </div>
   </div>
 </section>
 if (overview?.period?.days !== days) return <div className="factory-dashboard">{toolbar}<section className="panel api-state" aria-live="polite"><h2>{error || 'Loading selected period…'}</h2></section></div>
 return <div className="factory-dashboard overview-redesign">
   {days>1&&<p className="data-pending">แสดงเฉพาะ Result ที่ยังเก็บในระบบ ข้อมูลของ WO ที่ถูกลบตาม Retention จะไม่รวมในยอดนี้</p>}
   {toolbar}
   {selectedDate && overview.period.hasArchivedProduction && <p className="data-pending">วันที่นี้มีข้อมูลที่เก็บเป็นสรุปรายวัน กราฟจึงแสดงยอดรวมทั้งวัน และรายการผลรายชิ้นอาจไม่ครบ</p>}
   {<section className="result-kpis" aria-label="Result totals" aria-busy={loading}>
    {[['PASS',overview?.production?.passAttempts,'pass'],['Material Fail',overview?.production?.failAttempts,'fail'],['TEST FAIL',overview?.production?.testFailAttempts,'test-fail'],['Total results',(overview?.production?.passAttempts??0)+(overview?.production?.failAttempts??0)+(overview?.production?.testFailAttempts??0),'total']].map(([label,value,tone])=><article key={label} className={tone}><span>{label}</span><strong>{overview?.period?.days===days?Number(value??0).toLocaleString():'—'}</strong><small>Attempts · {periodLabel}</small></article>)}
   </section>}
   {loading&&<div className="data-pending"><Icon name="clock"/><div><strong>Loading production data</strong><span>Connecting to Rotor Monitor API...</span></div></div>}
   {error&&<div className="data-pending api-error"><Icon name="bell"/><div><strong>Dashboard API unavailable</strong><span>{error}</span></div></div>}
   {overview?.productionIssues?.length>0&&<section className="production-issues" aria-label="Production issues" aria-live="polite">
     <div className="production-issues-head"><Icon name="bell"/><div><strong>Production needs attention</strong><span>WO full / closed or production line locked · incidents remain until verified or resolved</span></div><button onClick={()=>navigate(`/${systemKey}/issues`)}>View all issues</button><b>{overview.productionIssueCount ?? overview.productionIssues.length} active</b></div>
     <div className="production-issues-list">{overview.productionIssues.map(issue=><button key={`${issue.machineId}:${issue.workOrder}`} onClick={()=>issue.lastEventId?openRecord(issue.lastEventId):openMachine(issue.machineId)}>
       <strong>{issue.machineId}</strong><span>WO <WorkOrderLink value={issue.workOrder}/><br/>{summarizeAlarmReason(issue.lastFailureMessage||issue.lastFailureCode||issue.category.replaceAll('_',' '))}</span><small>{issue.status} · {issue.occurrenceCount} occurrence{issue.occurrenceCount===1?'':'s'} · {new Date(issue.lastSeenAt).toLocaleTimeString()}</small><Icon name="chev" size={15}/>
     </button>)}</div>
   </section>}
   <section className="floor-kpis" aria-label="Production summary">
     {<><article className="result-pass"><span>PASS</span><strong>{Number(overview?.production?.passAttempts??0).toLocaleString()}</strong><p>Attempts · {periodLabel}</p></article><article className="result-fail"><span>Material Fail</span><strong>{Number(overview?.production?.failAttempts??0).toLocaleString()}</strong><p>Attempts · {periodLabel}</p></article><article className="result-test-fail"><span>TEST FAIL</span><strong>{Number(overview?.production?.testFailAttempts??0).toLocaleString()}</strong><p>Attempts · {periodLabel}</p></article><article className="result-total"><span>Total results</span><strong>{Number((overview?.production?.passAttempts??0)+(overview?.production?.failAttempts??0)+(overview?.production?.testFailAttempts??0)).toLocaleString()}</strong><p>All production attempts</p></article></>}
     <article className="overview-online-card"><span>Online machines</span><strong>{running}<small>/ {machineTotal}</small></strong><p>{selectedDate ? 'Current machine snapshot' : `${offline} offline · ${idle} idle · ${maintenance} maintenance · ${alarmCount} alarm`}</p></article>
     <article className="overview-yield-card"><span>Pass rate</span><strong>{Number(passRate).toFixed(1)}<small>%</small></strong><div className="overview-yield-track" aria-hidden="true"><i style={{ width: `${Math.max(0, Math.min(100, Number(passRate)))}%` }}/></div><p>PASS attempts ÷ total results</p></article>
     <article><span>Average cycle time</span><strong>{averageCycle==null?'—':Number(averageCycle).toFixed(1)}{averageCycle!=null&&<small>sec</small>}</strong><p>Valid PASS, Material Fail &amp; TEST FAIL attempts · {periodLabel}</p></article>
   </section>
   {attention.length>0&&<div className="floor-alert"><Icon name="bell"/><strong>Requires attention</strong><span>{attention.map(machine=>`${machine.name} — ${machine.status}`).join(' / ')}</span></div>}
   <section className="visual-dashboard"><ProductionChart data={outputSeries} bucket={overview.period.bucket}/><FleetStatusChart machines={machines} summary={statusSummary} live={live}/>{!selectedDate && <LatestMachineStatus key={`${systemKey}:${days}`} days={days} processType={system.processType} openMachine={openMachine} openAllMachines={()=>navigate(`/${systemKey}/machines`)} live={live}/>}{<OutputByMachineChart machines={overview?.topOutputMachines??[]} openMachine={openMachine} days={days} periodLabel={periodLabel}/>}{!selectedDate && <RunningWorkOrdersChart canCloseOrders={canCloseOrders} key={system.processType} processType={system.processType} total={overview.openWorkOrderCount} running={overview.runningWorkOrderCount} items={overview?.runningWorkOrders} windowMinutes={overview?.runningWorkOrderWindowMinutes}/>}<OperatorRanking key={selectedDate || "rolling"} processType={system.processType} selectedPeriod={selectedDate ? overview.period : null} periodLabel={periodLabel} partialHistory={overview.period.hasArchivedProduction}/></section>
   <RecentLogs rows={recentRows} onOpenRecord={openRecord}/>
 </div>
}
export default Overview

