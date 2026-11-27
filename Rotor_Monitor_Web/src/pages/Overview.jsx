import { useEffect, useState } from 'react'
import { MachineDurationPanel } from '../components/MachineStatusDuration.jsx'
import { Icon, RecentLogs } from '../components/Dashboard.jsx'
import ProductionChart from '../components/ProductionResultsChart.jsx'
import { rotorApi, toLogRow } from '../api/rotorApi.js'
import { navigate } from '../useRoute.js'
import { startDurationRefresh } from '../utils/durationRefresh.js'
import { summarizeAlarmReason } from '../utils/machineStatus.js'

const machineStatuses=['Online','Offline','Idle','Maintenance','CALCULATE','Alarm']
const statusColors={Online:'#16865f',Offline:'#8995a5',Idle:'#3b82f6',Maintenance:'#e79a34',CALCULATE:'#8b5cf6',Alarm:'#d14343'}

function FleetStatusChart({machines,summary,live}){
 const counts=summary?{Online:summary.online,Offline:summary.offline,Idle:summary.idle,Maintenance:summary.maintenance,CALCULATE:summary.calculate,Alarm:summary.alarm}:Object.fromEntries(machineStatuses.map(status=>[status,machines.filter(m=>m.status===status).length]))
 const statuses=machineStatuses.map(status=>({status,count:counts[status]})).filter(x=>x.count)
 let cursor=0
 const actualTotal=summary?.total??machines.length
 const total=Math.max(actualTotal,1)
 const stops=statuses.length?statuses.map(item=>{const start=cursor;cursor+=item.count/total*100;return `${statusColors[item.status]} ${start}% ${cursor}%`}).join(','):'#dfe5ec 0 100%'
 return <article className="visual-panel fleet-chart"><div className="visual-heading"><div><h2>Machine Status</h2><p>Latest machine state</p></div><span className="chart-live"><i/>{live?'LIVE':'SNAPSHOT'}</span></div><div className="fleet-chart-body"><div className="fleet-donut" style={{background:`conic-gradient(${stops})`}}><div><strong>{actualTotal}</strong><span>TOTAL M/C</span></div></div><div className="fleet-legend">{statuses.map(item=><div key={item.status}><i style={{background:statusColors[item.status]}}/><span>{item.status}</span><strong>{item.count}</strong><small>{Math.round(item.count/total*100)}%</small></div>)}</div></div><div className="fleet-summary"><span><b>{counts.Online}</b> Online</span><span><b>{counts.Offline}</b> Offline</span><span><b>{counts.Idle}</b> Idle</span><span><b>{counts.Maintenance}</b> Maintenance</span><span><b>{counts.CALCULATE || 0}</b> CALCULATE</span><span><b>{counts.Alarm}</b> Alarm</span></div></article>
}

function OutputByMachineChart({machines,openMachine,days}){
 const max=Math.max(...machines.map(m=>m.output),1)
 return <article className="visual-panel output-bars ranked-output"><div className="visual-heading"><div><h2>Top 5 Machines by Output</h2><p>Latest PASS pieces · {days===1?'Today':`Last ${days} days`} · highest output first</p></div><span className="chart-unit">PCS</span></div>{machines.length===0?<div className="work-order-empty">No PASS output in this period.</div>:<><div className="bar-scale"><span>0</span><span>{Math.round(max/2).toLocaleString()}</span><span>{max.toLocaleString()}</span></div><div className="bar-list">{machines.map((m,index)=><button key={m.machineId} onClick={()=>openMachine(m.machineId)}><span className="output-rank">{index+1}</span><span className="bar-label"><strong>{m.machineName}</strong><small>{m.machineId}</small></span><span className="bar-track"><i style={{width:`${m.output/max*100}%`}}/></span><span className="ranked-output-total">{m.output.toLocaleString()} <small>pcs</small></span></button>)}</div></>}</article>
}

function RunningWorkOrdersChart({items=[],windowMinutes=30}){
 return <article className="visual-panel output-bars work-order-bars"><div className="visual-heading"><div><h2>Running Work Orders</h2><p>Machine output within the last {windowMinutes} min · cumulative PASS against target</p></div><span className="chart-unit">{items.length} WO</span></div>{items.length===0?<div className="work-order-empty">No machine output within the active window.</div>:<div className="bar-list work-order-list">{items.map(item=>{const progress=Math.min(100,Math.max(0,Number(item.progressPercent||0)));return <button key={item.workOrder} onClick={()=>navigate(`/wo-yield?workOrder=${encodeURIComponent(item.workOrder)}`)}><span className="bar-label"><strong>{item.workOrder}</strong><small>{item.model||'Model not supplied'}</small></span><span className="bar-track"><i style={{width:`${progress}%`}}><em>{progress.toFixed(1)}%</em></i></span><span className="wo-bar-output"><strong>{Number(item.actualQty||0).toLocaleString()}</strong><small>/ {Number(item.targetQty||0).toLocaleString()} pcs</small></span><span className="bar-state running"><i/>{item.machineCount} M/C</span></button>})}</div>}</article>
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

function Overview({system,systemKey,machines,overview,live=false,outputSeries,recentResults,loading,error,openMachine,openRecord,days=1,onDaysChange}){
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
 if(overview?.period?.days!==days) return <section className="panel api-state" aria-live="polite"><h2>{error?'Unable to load selected period':'Loading selected period…'}</h2><p>{error||'Updating all dashboard values together.'}</p>{error&&<button onClick={()=>onDaysChange(overview?.period?.days??1)}>Return to previous period</button>}</section>
 return <div className="factory-dashboard">
   {days>1&&<p className="data-pending">แสดงเฉพาะ Result ที่ยังเก็บในระบบ ข้อมูลของ WO ที่ถูกลบตาม Retention จะไม่รวมในยอดนี้</p>}
   {<section className="overview-period"><div><strong>Production period</strong><p>{overview?.period ? `${overview.period.from.slice(0,10)} — ${overview.period.to.slice(0,10)}` : 'Loading period…'} · Machine availability is live</p></div><div role="group" aria-label="Production period">{[[1,'วันนี้'],[7,'7 วัน'],[30,'30 วัน']].map(([value,label])=><button key={value} aria-pressed={days===value} onClick={()=>onDaysChange(value)}>{label}</button>)}</div></section>}
   {<section className="result-kpis" aria-label="Result totals" aria-busy={loading}>
    {[['PASS',overview?.production?.passAttempts,'pass'],['Material Fail',overview?.production?.failAttempts,'fail'],['TEST FAIL',overview?.production?.testFailAttempts,'test-fail'],['Total results',(overview?.production?.passAttempts??0)+(overview?.production?.failAttempts??0)+(overview?.production?.testFailAttempts??0),'total']].map(([label,value,tone])=><article key={label} className={tone}><span>{label}</span><strong>{overview?.period?.days===days?Number(value??0).toLocaleString():'—'}</strong><small>Attempts · {days===1?'Today':`Last ${days} days`}</small></article>)}
   </section>}
   <div className="factory-title"><div><span>PRODUCTION MONITOR</span><h1>{system.name}</h1><p>{days===1?'Today':`Last ${days} days`}</p></div><span className="data-status-label">{live?'LIVE DATA':overview?'API DATA':'CONNECTING'}</span></div>
   {loading&&<div className="data-pending"><Icon name="clock"/><div><strong>Loading production data</strong><span>Connecting to Rotor Monitor API...</span></div></div>}
   {error&&<div className="data-pending api-error"><Icon name="bell"/><div><strong>Dashboard API unavailable</strong><span>{error}</span></div></div>}
   {overview?.productionIssues?.length>0&&<section className="production-issues" aria-label="Production issues" aria-live="polite">
     <div className="production-issues-head"><Icon name="bell"/><div><strong>Production needs attention</strong><span>WO full / closed or production line locked · incidents remain until verified or resolved</span></div><button onClick={()=>navigate(`/${systemKey}/issues`)}>View all issues</button><b>{overview.productionIssueCount ?? overview.productionIssues.length} active</b></div>
     <div className="production-issues-list">{overview.productionIssues.map(issue=><button key={`${issue.machineId}:${issue.workOrder}`} onClick={()=>issue.lastEventId?openRecord(issue.lastEventId):openMachine(issue.machineId)}>
       <strong>{issue.machineId}</strong><span>WO {issue.workOrder}<br/>{summarizeAlarmReason(issue.lastFailureMessage||issue.lastFailureCode||issue.category.replaceAll('_',' '))}</span><small>{issue.status} · {issue.occurrenceCount} occurrence{issue.occurrenceCount===1?'':'s'} · {new Date(issue.lastSeenAt).toLocaleTimeString()}</small><Icon name="chev" size={15}/>
     </button>)}</div>
   </section>}
   <section className="floor-kpis" aria-label="Production summary">
     {<><article className="result-pass"><span>PASS</span><strong>{Number(overview?.production?.passAttempts??0).toLocaleString()}</strong><p>Attempts · {days===1?'Today':`Last ${days} days`}</p></article><article className="result-fail"><span>Material Fail</span><strong>{Number(overview?.production?.failAttempts??0).toLocaleString()}</strong><p>Attempts · {days===1?'Today':`Last ${days} days`}</p></article><article className="result-test-fail"><span>TEST FAIL</span><strong>{Number(overview?.production?.testFailAttempts??0).toLocaleString()}</strong><p>Attempts · {days===1?'Today':`Last ${days} days`}</p></article><article className="result-total"><span>Total results</span><strong>{Number((overview?.production?.passAttempts??0)+(overview?.production?.failAttempts??0)+(overview?.production?.testFailAttempts??0)).toLocaleString()}</strong><p>All production attempts</p></article></>}
     <article><span>Online machines</span><strong>{running}<small>/ {machineTotal}</small></strong><p>{offline} offline · {idle} idle · {maintenance} maintenance · {statusSummary?.calculate ?? machines.filter(m => m.status === 'CALCULATE').length} CALCULATE · {alarmCount} alarm</p></article>
     <article><span>Pass rate</span><strong>{Number(passRate).toFixed(1)}<small>%</small></strong><p>{overview?.production?.passAttempts??'—'} PASS · {overview?.production?.failAttempts??'—'} Material Fail · {overview?.production?.testFailAttempts??'—'} TEST FAIL</p></article>
     <article><span>Average cycle time</span><strong>{averageCycle==null?'—':Number(averageCycle).toFixed(1)}{averageCycle!=null&&<small>sec</small>}</strong><p>Valid PASS, Material Fail &amp; TEST FAIL attempts · {days===1?'Today':`Last ${days} days`}</p></article>
   </section>
   {attention.length>0&&<div className="floor-alert"><Icon name="bell"/><strong>Requires attention</strong><span>{attention.map(machine=>`${machine.name} — ${machine.status}`).join(' / ')}</span></div>}
   <section className="visual-dashboard"><ProductionChart data={outputSeries} bucket={days===1?'hour':'day'}/><FleetStatusChart machines={machines} summary={statusSummary} live={live}/><LatestMachineStatus key={`${systemKey}:${days}`} days={days} processType={system.processType} openMachine={openMachine} openAllMachines={()=>navigate(`/${systemKey}/machines`)} live={live}/><OutputByMachineChart machines={overview?.topOutputMachines??[]} openMachine={openMachine} days={days}/>{<RunningWorkOrdersChart items={overview?.runningWorkOrders} windowMinutes={overview?.runningWorkOrderWindowMinutes}/>}</section>
   <RecentLogs rows={recentRows} onOpenRecord={openRecord}/>
 </div>
}
export default Overview

