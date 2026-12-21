import WorkOrderLink from './WorkOrderLink.jsx'
const iconPaths={settings:<><path d="M10 2h4l.8 3 2 .9 2.8-1.5 2 3.5-2.2 2.1v2l2.2 2.1-2 3.5-2.8-1.5-2 .9-.8 3h-4l-.8-3-2-.9-2.8 1.5-2-3.5 2.2-2.1v-2L2.4 7.9l2-3.5 2.8 1.5 2-.9L10 2Z"/><circle cx="12" cy="11" r="3"/></>,profile:<><rect x="5" y="3" width="14" height="18" rx="2"/><path d="M9 8h6m-6 4h6m-6 4h4"/></>,grid:<><rect x="3" y="3" width="7" height="7" rx="2"/><rect x="14" y="3" width="7" height="7" rx="2"/><rect x="3" y="14" width="7" height="7" rx="2"/><rect x="14" y="14" width="7" height="7" rx="2"/></>,machine:<><circle cx="12" cy="12" r="3"/><circle cx="12" cy="12" r="8"/><path d="M12 4V1m0 22v-3M4 12H1m22 0h-3"/></>,list:<><path d="M9 6h12M9 12h12M9 18h12M3 6h.01M3 12h.01M3 18h.01"/></>,search:<><circle cx="11" cy="11" r="7"/><path d="m20 20-4-4"/></>,bell:<><path d="M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9M10 21h4"/></>,chev:<path d="m9 18 6-6-6-6"/>,down:<path d="m6 9 6 6 6-6"/>,back:<path d="m15 18-6-6 6-6"/>,check:<path d="m5 12 4 4L19 6"/>,clock:<><circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/></>,refresh:<><path d="M20 6v5h-5"/><path d="M4 18v-5h5"/><path d="M6.1 9a7 7 0 0 1 11.5-2.6L20 11M4 13l2.4 4.6A7 7 0 0 0 17.9 15"/></>,link:<><path d="M10 13a5 5 0 0 0 7 0l2-2a5 5 0 0 0-7-7l-1 1M14 11a5 5 0 0 0-7 0l-2 2a5 5 0 0 0 7 7l1-1"/></>,calendar:<><rect x="3" y="5" width="18" height="16" rx="2"/><path d="M16 3v4M8 3v4M3 10h18"/></>,download:<><path d="M12 3v12m-4-4 4 4 4-4M5 20h14"/></>,bolt:<path d="m13 2-9 12h7l-1 8 9-12h-7Z"/>}
const Icon=({name,size=20})=><svg className="icon" width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round">{iconPaths[name]}</svg>

import { systems } from '../data/dashboardData.js'
import { useState } from 'react'
import './MesDeliveryBadge.css'
import { DeliveryHistory } from './PartDeliveries.jsx'



function UserAvatar({username,roles,photo}){
 const [failed,setFailed]=useState(false)
 const rotorRoles=(roles??[]).filter(role=>String(role).toLowerCase().startsWith('rotor_'))
 const roleText=rotorRoles.length?rotorRoles.join(', '):'—'
 return <div className="rotor-user-avatar" title={roleText}>{photo&&!failed?<img src={photo} alt={`${username} profile`} onError={()=>setFailed(true)}/>:username?.slice(0,2).toUpperCase()}</div>
}

function Sidebar({systemKey,changeSystem,page,setPage,machineCount,username,roles,photo,onLogout}){
 const submenus=[['overview','grid','Overview'],['machines','machine','Machines'],['issues','bell','Production Issues']]
 return <aside className="sidebar"><div className="logo"><div><Icon name="machine"/></div><span><strong>ROTOR</strong><small>TRACE HUB</small></span></div><p className="side-label">PRODUCTION SYSTEMS</p><div className="system-accordion">{Object.entries(systems).map(([k,s])=><section className={'system-group '+(systemKey===k?'open':'')} key={k}><button className="system-main" onClick={()=>changeSystem(k)} aria-expanded={systemKey===k}><b>{s.short}</b><span><strong>{s.name}</strong>{k===systemKey&&machineCount!=null&&<small>{machineCount} machines</small>}</span><Icon name="chev" size={16}/></button>{systemKey===k&&<nav className="system-submenu">{submenus.map(([subKey,icon,label])=><button key={subKey} title={label} aria-label={label} className={page===subKey?'active':''} onClick={()=>setPage(subKey)}><i className="submenu-icon"><Icon name={icon} size={19}/></i><span>{label}</span></button>)}</nav>}</section>)}</div>
 <button type="button" className={`sidebar-primary-link ${page==='wo-yield'?'active':''}`} onClick={()=>setPage('wo-yield')}><span><Icon name="list" size={19}/></span><strong>WO Yield</strong></button>
 <button type="button" className={`sidebar-primary-link ${page==='upcoming-wo'?'active':''}`} onClick={()=>setPage('upcoming-wo')}><span><Icon name="calendar" size={19}/></span><strong>Schedules WO</strong></button>
 <button type="button" className={`sidebar-primary-link ${page==='system-jobs'?'active':''}`} onClick={()=>setPage('system-jobs')}><span><Icon name="grid" size={19}/></span><strong>System Jobs</strong></button>
 <div className="sidebar-account">
   <a className="sidebar-primary-link sidebar-external-link" href="http://10.192.128.242:5106/"
      target="_blank" rel="noopener noreferrer" aria-label="Open linked website in a new tab" title="Open linked website">
     <span aria-hidden="true"><Icon name="link" size={19}/></span>
     <strong>Open website</strong>
   </a>
   <div className="user"><UserAvatar key={photo} username={username} roles={roles} photo={photo}/><span><strong>{username}</strong><button type="button" className="logout-button" onClick={onLogout}>Sign out</button></span></div>
 </div></aside>
}
function Topbar({system,connected,username,roles,photo,children}){return <header><div className="crumb"><span>Rotor Traceability</span><Icon name="chev" size={13}/><b>{system.name}</b></div><div className="head-actions">{children}<span className={'live '+(connected===false?'disconnected':'')}><i/>{connected===false?'RECONNECTING':connected===null?'API':'LIVE'}</span><span className="date">{new Date().toLocaleString('en-GB',{timeZone:'Asia/Bangkok',dateStyle:'medium',timeStyle:'short'})}</span><UserAvatar key={photo} username={username} roles={roles} photo={photo}/></div></header>}

function PageTitle({system,title,sub,back}){return <div className="page-title"><div>{back&&<button className="back" onClick={back}><Icon name="back" size={18}/></button>}<span><small>{system.name.toUpperCase()}</small><h1>{title}</h1><p>{sub}</p></span></div></div>}

function Stat({label,value,unit,trend,icon}){return <article className="stat"><div className="stat-icon"><Icon name={icon}/></div><div><span>{label}</span><strong>{value} <small>{unit}</small></strong><p>{trend}</p></div></article>}
function ProductionChart({data,bucket='hour'}){
 const isLive=Array.isArray(data)
 const hasData=!isLive||data.length>0
 const series=isLive?data.map(item=>({pass:Number(item.pass??item.output)||0,fail:Number(item.fail)||0})):[]
 const totals=series.map(item=>item.pass+item.fail)
 const rawMax=Math.max(...totals,1)
 const scaleMax=rawMax<=4?4:rawMax
 const chartPoints=series.map((item,index)=>({
  x:series.length===1?350:(index+.5)*700/series.length,
  pass:item.pass,
  fail:item.fail,
  passHeight:item.pass/scaleMax*155,
  failHeight:item.fail/scaleMax*155,
  total:item.pass+item.fail
 }))
 const labels=isLive?data.map(item=>bucket==='day'?`${String(item.day).padStart(2,'0')}/${String(item.month).padStart(2,'0')}`:`${String(item.hour??0).padStart(2,'0')}:00`):[]
 const ticks=[scaleMax,scaleMax*.67,scaleMax*.33,0]
 const barWidth=Math.min(34,Math.max(12,480/Math.max(chartPoints.length,1)))
 return <article className="panel chart-panel"><SectionHead title="Production Results" sub={bucket==='day'?'Daily PASS and FAIL attempts':'Hourly PASS and FAIL attempts'}/><div className="production-legend"><span className="pass"><i/>PASS</span><span className="fail"><i/>FAIL</span></div><div className="chart"><div className="y-axis">{ticks.map((tick,index)=><span key={index}>{Math.round(tick).toLocaleString()}</span>)}</div><svg viewBox="0 0 700 205" preserveAspectRatio="xMidYMid meet">{[25,75,125,175].map(y=><line key={y} x1="0" x2="700" y1={y} y2={y} stroke="#e9edf3" strokeDasharray="4 5"/>)}{hasData&&chartPoints.map(point=><g key={`${point.x}-${point.pass}-${point.fail}`}><rect x={point.x-barWidth/2} y={190-point.passHeight} width={barWidth} height={point.passHeight} rx="3" fill="#24815f"/><rect x={point.x-barWidth/2} y={190-point.passHeight-point.failHeight} width={barWidth} height={point.failHeight} rx="3" fill="#d85b4f"/><text x={point.x} y={Math.max(15,177-point.passHeight-point.failHeight)} textAnchor="middle" fill="#40574b" fontSize="12" fontWeight="700">{point.total.toLocaleString()}</text></g>)}{!hasData&&<text x="350" y="108" textAnchor="middle" fill="#829188" fontSize="13">No production results yet</text>}</svg><div className="x-axis">{hasData?labels.map((label,index)=><span style={{flex:1,textAlign:'center'}} key={`${label}-${index}`}>{labels.length<=8||index%Math.ceil(labels.length/8)===0?label:''}</span>):<span>No results</span>}</div></div></article>
}
/* Kept as an alternate presentation for future use. */
function ProductionPerformanceChart({data,bucket='hour'}){
 const isLive=Array.isArray(data)
 const hasData=!isLive||data.length>0
 if(!hasData)return <ProductionChart data={data} bucket={bucket}/>
 const series=isLive?data.map(item=>({pass:Number(item.pass??item.output)||0,fail:Number(item.fail)||0})):[]
 const labels=isLive?data.map(item=>bucket==='day'?`${String(item.day).padStart(2,'0')}/${String(item.month).padStart(2,'0')}`:`${String(item.hour??0).padStart(2,'0')}:00`):[]
 const pass=series.reduce((sum,item)=>sum+item.pass,0)
 const fail=series.reduce((sum,item)=>sum+item.fail,0)
 const total=pass+fail
 const passRate=total?pass/total*100:0
 const max=Math.max(...series.map(item=>item.pass+item.fail),1)
 return <article className="panel chart-panel production-performance"><SectionHead title="Production Results" sub={bucket==='day'?'Daily PASS and FAIL attempts':'Hourly PASS and FAIL attempts'}/><div className="production-performance-body"><div className="result-mix"><div className="result-donut" style={{'--pass-rate':`${passRate}%`}}><span><strong>{passRate.toFixed(1)}<small>%</small></strong><em>PASS RATE</em></span></div><div className="result-mix-counts"><p className="pass"><i/><span>PASS</span><strong>{pass.toLocaleString()}</strong></p><p className="fail"><i/><span>FAIL</span><strong>{fail.toLocaleString()}</strong></p><p className="total"><span>TOTAL</span><strong>{total.toLocaleString()}</strong></p></div></div><div className="result-trend"><div className="trend-head"><strong>{bucket==='day'?'Daily trend':'Hourly trend'}</strong><span>Attempts</span></div><div className="trend-bars">{series.map((item,index)=>{const totalValue=item.pass+item.fail;return <div className="trend-column" key={`${labels[index]}-${index}`}><b>{totalValue}</b><span className="trend-stack" title={`${labels[index]} · PASS ${item.pass} · FAIL ${item.fail}`}><i className="fail" style={{height:`${item.fail/max*100}%`}}/><i className="pass" style={{height:`${item.pass/max*100}%`}}/></span><small>{labels.length<=8||index%Math.ceil(labels.length/8)===0?labels[index]:''}</small></div>})}</div></div></div></article>
}
void ProductionPerformanceChart
function ProductionComboChart({data,bucket='hour'}){
 const items=Array.isArray(data)?data:[]
 if(items.length===0)return <article className="panel chart-panel production-combo production-combo-empty"><SectionHead title="Production Results" sub={bucket==='day'?'Daily PASS and FAIL attempts':'Hourly PASS and FAIL attempts'}/><div className="combo-legend"><span className="pass"><i/>PASS</span><span className="fail"><i/>FAIL</span></div><div className="production-empty" role="status">No production results yet</div></article>
 const series=items.map(item=>({pass:Number(item.pass??item.output)||0,fail:Number(item.fail)||0}))
 const labels=items.map(item=>bucket==='day'?`${String(item.day).padStart(2,'0')}/${String(item.month).padStart(2,'0')}`:`${String(item.hour??0).padStart(2,'0')}:00`)
 const max=Math.max(...series.map(item=>item.pass+item.fail),1)
 const scaleMax=max<=4?4:Math.ceil(max/10)*10
 const points=series.map((item,index)=>({x:(index+.5)*700/series.length,y:190-(item.pass+item.fail)/scaleMax*150,pass:item.pass,fail:item.fail,total:item.pass+item.fail}))
 const linePoints=points.map(point=>`${point.x},${point.y}`).join(' ')
 const barWidth=Math.min(24,Math.max(7,210/series.length))
 return <article className="panel chart-panel production-combo"><SectionHead title="Production Results" sub={bucket==='day'?'Daily PASS and FAIL attempts':'Hourly PASS and FAIL attempts'}/><div className="combo-legend"><span className="pass"><i/>PASS</span><span className="fail"><i/>FAIL</span><span className="total"><i/>TOTAL RESULTS</span></div><div className="combo-chart"><div className="combo-y-axis">{[scaleMax,scaleMax*.75,scaleMax*.5,scaleMax*.25,0].map((value,index)=><span key={index}>{Math.round(value)}</span>)}</div><svg viewBox="0 0 700 225" preserveAspectRatio="xMidYMid meet">{[40,77.5,115,152.5,190].map(y=><line key={y} x1="0" x2="700" y1={y} y2={y} stroke="#dfe8e3" strokeDasharray="4 5"/>)}{points.map((point,index)=><g key={`${point.x}-bars`}><rect className="chart-bar" x={point.fail>0?point.x-barWidth-2:point.x-barWidth/2} y={190-point.pass/scaleMax*150} width={barWidth} height={point.pass/scaleMax*150} rx="3" fill="#24815f"><title>{`${labels[index]} · PASS: ${point.pass}`}</title></rect><rect className="chart-bar" x={point.pass>0?point.x+2:point.x-barWidth/2} y={190-point.fail/scaleMax*150} width={barWidth} height={point.fail/scaleMax*150} rx="3" fill="#d85b4f"><title>{`${labels[index]} · FAIL: ${point.fail}`}</title></rect></g>)}<polyline points={linePoints} fill="none" stroke="#ee8b2d" strokeWidth="3" vectorEffect="non-scaling-stroke"/>{points.map(point=><g key={`${point.x}-point`}><circle cx={point.x} cy={point.y} r="5" fill="#fff" stroke="#ee8b2d" strokeWidth="3" vectorEffect="non-scaling-stroke"/><text x={point.x} y={point.y-11} textAnchor="middle" fill="#9a5a1d" fontSize="11" fontWeight="700">{point.total}</text></g>)}</svg><div className="combo-x-axis">{labels.map((label,index)=><span key={`${label}-${index}`}>{labels.length<=8||index%Math.ceil(labels.length/8)===0?label:''}</span>)}</div></div></article>
}
function StatusPanel({machines}){let groups=['Online','Idle','Alarm'];return <article className="panel status-panel"><SectionHead title="Machine Status" sub="Current machine state"/><div className="availability"><div className="availability-ring" style={{'--online':`${machines.length?machines.filter(m=>m.status==='Online').length/machines.length*100:0}%`}}><span><strong>{machines.length}</strong><small>MACHINES</small></span></div><div>{groups.map(s=>{let n=machines.filter(m=>m.status===s).length;return n>0&&<p key={s} className={s.toLowerCase()}><i/>{s}<strong>{n}</strong></p>})}</div></div></article>}
function SectionHead({title,sub,action}){return <div className="section-head"><div><h2>{title}</h2><p>{sub}</p></div>{action&&<button>{action}<Icon name="chev" size={15}/></button>}</div>}
function MachineCard({machine,open,accent}){let max=machine.speed>100?5000:40;return <button className="machine-card" onClick={open}><div className="mc-top"><div className="machine-art" style={{'--mc':accent}}><i/><b/></div><span className={'badge '+machine.status.toLowerCase()}><i/>{machine.status}</span><Icon name="chev" size={17}/></div><h3>{machine.name}</h3><p>{machine.id}</p><div className="mc-values"><span>Current speed<strong>{machine.speed.toLocaleString()} <small>{machine.speed>100?'RPM':'pcs/min'}</small></strong></span><span>Today output<strong>{machine.output.toLocaleString()} <small>pcs</small></strong></span></div><div className="load"><i style={{width:`${Math.max(3,machine.speed/max*100)}%`,background:accent}}/></div></button>}
function RecentLogs({ onOpenRecord, rows = [] }) {
  return <section className="panel recent">
    <SectionHead title="Recent System Activity" sub="Latest completed production records"/>
    <MesLogTable rows={rows} onOpenRecord={onOpenRecord} showMachine/>
  </section>
}

export function MesLogTable({ rows, ...props }) {
  const [delivery, setDelivery] = useState(null)
  const current = delivery && (rows.find(row => row.mesDeliveryId === delivery.mesDeliveryId) ?? delivery)
  return <>
    <LogTable {...props} rows={rows} showMesStatus onOpenMesStatus={setDelivery}/>
    {current && <DeliveryHistory row={current} close={() => setDelivery(null)}/>}
  </>
}

function LogTable({rows,showPartNo=false,detailed,onOpenRecord,showMachine=false,showMesStatus=false,onOpenMesStatus,showOpCycleTime=false,showTestCycleTime=true}){return <div className="table-wrap"><table><thead><tr>{['TIME',...(showMachine?['MACHINE']:[]),'OPERATOR ID',showPartNo?'PART NO':'SERIAL NUMBER','WORK ORDER','MODEL','SHIFT',...(detailed?[...(showTestCycleTime?['TEST CYCLE TIME']:[]),...(showOpCycleTime?['OP CYCLE TIME']:[]),'END TIME']:[]),'OUTPUT',...(showMesStatus?['PRODUCTION TYPE','MES STATUS']:[]),''].map((x,i)=><th key={i}>{x}</th>)}</tr></thead><tbody>{rows.map((r,index)=>{const recordKey=r.eventId||r.serial;return <tr className={onOpenRecord?'clickable-row':''} key={`${recordKey}-${index}`} onClick={onOpenRecord?()=>onOpenRecord(recordKey):undefined}><td><span className="time"><i/>{r.time}</span></td>{showMachine&&<td><span className="table-machine"><strong>{r.machineName||r.machine||'—'}</strong><small>{r.machine&&r.machine!==r.machineName?r.machine:''}</small></span></td>}<td>{r.operation}</td><td><strong>{showPartNo?(r.partNo||'—'):r.serial}</strong></td><td><WorkOrderLink value={r.work}/></td><td>{r.model}</td><td>{r.shift}</td>{detailed&&<>{showTestCycleTime && <td>{r.cycleTime}</td>}{showOpCycleTime && <td title={r.opCycleDescription}>{r.opCycleTime}</td>}<td>{r.end}</td></>}<td><span className={'output '+r.output.toLowerCase()}><Icon name={r.output==='PASS'?'check':'clock'} size={12}/>{r.output}</span></td>{showMesStatus && <><td>{r.extensionNo ? <span className="extra-production">Overproduction #{r.extensionNo}</span> : 'Normal'}</td><td><MesStatus row={r} onOpen={onOpenMesStatus}/></td></>}<td><button aria-label={onOpenRecord?`View balance detail for ${r.serial}`:'View record'} onClick={event=>{event.stopPropagation();onOpenRecord?.(recordKey)}}><Icon name="chev" size={15}/></button></td></tr>})}</tbody></table></div>}

export { Icon, Sidebar, Topbar, PageTitle, Stat, ProductionComboChart as ProductionChart, StatusPanel, SectionHead, MachineCard, RecentLogs, LogTable }
function MesStatus({ row, onOpen }) {
  const labels = {
    QUEUED: 'Queued',
    VERIFYING_GROUP: 'Checking MES group',
    GROUP_NOT_FOUND: 'Group not found',
    SEND_FAILED: 'Send failed',
    WAITING_PROFILE: 'Waiting for profile',
    SENDING: 'Sending',
    SENT: 'Sent',
    SENT_PENDING_PROFILE: 'Sent · verifying profile',
    UNVERIFIED: 'Unverified',
    MANUAL_CANCELLED: 'Manually cancelled',
    RECOVERED: 'Route recovered',
    LINE_LOCKED: 'Line locked',
    WO_PAUSED: 'WO paused',
    WO_NOT_OPEN: 'WO not open',
    WAITING_MES_UNLOCK: 'Waiting MES Unlock',
    NEEDS_REVIEW: 'Needs review',
    MES_FULL: 'MES Full',
    MES_CLOSED: 'MES Closed',
    WO_FULL: 'WO full',
    EXCLUDED_NG: 'Excluded (NG)',
  }
  if (!row.mesStatus) return '—'
  const label = labels[row.mesLock?.holdState || row.mesStatus] ?? row.mesStatus
  return <button type="button" title={row.mesDetail || undefined} aria-label={label + " — delivery history"}
    className={`mes-delivery-badge mes-delivery-badge--${row.mesStatus.toLowerCase()}`}
    onClick={event => { event.stopPropagation(); onOpen?.(row) }}>
    {row.mesStatus === 'SENT' ? <Icon name="check" size={13}/> : <span className="mes-delivery-dot" aria-hidden="true"/>}
    {label}</button>
}
