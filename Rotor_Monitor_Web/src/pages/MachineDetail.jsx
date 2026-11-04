import { useState } from 'react'
import { PageTitle, Icon, Stat, SectionHead, LogTable } from '../components/Dashboard.jsx'
import ProductionChart from '../components/ProductionResultsChart.jsx'
import { formatDateTime, rotorApi, toLogRow } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import ParameterTrendChart from '../components/ParameterTrendChart.jsx'
import MachineLocation from '../components/MachineLocation.jsx'
import StatusStatistics from '../components/StatusStatistics.jsx'
import { effectiveMachineStatus, summarizeAlarmReason } from '../utils/machineStatus.js'
import { utcPeriod } from '../utils/productionPeriod.js'

const measurementOptions = [
  ['P1_mass', 'P1 Mass'], ['P1_Phase', 'P1 Phase'], ['P2_mass', 'P2 Mass'], ['P2_Phase', 'P2 Phase'],
  ['ST_mass', 'ST Mass'], ['ST_Phase', 'ST Phase'], ['Vib1', 'Vibration 1'], ['Vib_p1', 'Vibration P1'],
  ['Vib2', 'Vibration 2'], ['Vib_p2', 'Vibration P2'], ['RPM_Ref', 'RPM Reference'],
  ['RPM_Max', 'RPM Maximum'], ['RPM_Min', 'RPM Minimum'],
]

function MachineDetail({ machineId, system, systemKey, goBack, revision, liveState, statusNow }) {
  const [days, setDays] = useState(1)
  const [chartMode, setChartMode] = useState('result')
  const [parameter, setParameter] = useState('RPM_Ref')
  const isBalance = systemKey === 'balance'
  const period = utcPeriod(days)
  const dashboard = useApiResource(() => rotorApi.machineDashboard(machineId, period), [machineId, revision, days])
  const results = useApiResource(() => rotorApi.machineResults(machineId, { page: 1, includeTotal: false, pageSize: 5, ...period }), [machineId, revision, days])
  const parameterTrend = useApiResource(() => isBalance && chartMode === 'parameter' ? rotorApi.machineParameterTrend(machineId, { ...period, parameter, bucket: days === 1 ? 'hour' : 'day' }) : Promise.resolve(null), [isBalance, machineId, revision, days, chartMode, parameter])

  if (dashboard.loading && !dashboard.data) return <><PageTitle system={system} title={machineId} sub="Loading machine dashboard" back={goBack} showActions={false}/><div className="api-loading">Loading machine data...</div></>
  if (!dashboard.data) return <><PageTitle system={system} title={machineId} sub="Machine dashboard" back={goBack} showActions={false}/><div className="wo-empty"><h2>Machine data unavailable</h2><p>{dashboard.error || 'Machine not found'}</p></div></>

  const live = dashboard.data?.summary
  const machine = { id: live.machine.machineId, name: live.machine.machineName, status: liveState
      ? effectiveMachineStatus(liveState.status, liveState.lastHeartbeatAt, statusNow)
      : effectiveMachineStatus(live.machine.status, live.machine.lastHeartbeatAt, statusNow), speed: Math.round(live.production.averageRpm || 0), output: live.production.output, model: live.workOrder?.model || '—' }
  const hasStatusMessage = ['Alarm', 'Maintenance', 'CALCULATE'].includes(machine.status)
  const statusReason = hasStatusMessage
    ? String(liveState ? (liveState.message ?? '') : (live.machine.statusMessage ?? '')).trim()
    : ''
  const statusSummary = summarizeAlarmReason(statusReason)
  const production = live.production
  const workOrder = live.workOrder
  const rows = (results.data?.items || []).map(toLogRow)
  const periodLabel = days === 1 ? 'Today' : `Last ${days} days`

  return <>
    {dashboard.error && dashboard.data && <div className="api-inline-error" role="status">Unable to update production data. Showing the last loaded values. {dashboard.error}</div>}
    <div className="machine-title-row">
    <PageTitle system={system} title={machine.name} sub={`${machine.id} · Machine operation dashboard`} back={goBack} showActions={!isBalance}/>
    <MachineLocation key={machineId} machineId={machineId} location={live.machine.location} onSaved={location => dashboard.updateData(current => ({ ...current, summary: { ...current.summary, machine: { ...current.summary.machine, location } } }))}/>
    </div>
    <section className="overview-period machine-period"><div><strong>Production period</strong><p>{period.from.slice(0, 10)} — {period.to.slice(0, 10)} · Machine status is live</p></div><div role="group" aria-label="Machine production period">{[[1, 'Today'], [7, 'Last 7 days'], [30, 'Last 30 days']].map(([value, label]) => <button key={value} aria-pressed={days === value} onClick={() => setDays(value)}>{label}</button>)}</div></section>
    <section className="machine-hero"><div className="machine-identity"><div className="big-machine"><div className="disc"/><i/></div><div><span className={'badge ' + machine.status.toLowerCase()}><i/>{machine.status}</span><h2>{machine.name}</h2><p>M/C ID: <strong>{machine.id}</strong></p></div></div><div className="current-job"><small>GROUP / STATION / LINE</small><strong>{live.machine.groupName || '—'}</strong><span>{live.machine.stationName || '—'} · {live.machine.lineName || '—'}</span></div><div className="hero-metric"><small>PROGRAM VERSION</small><strong>{live.machine.programVersion || '—'}</strong><span>Machine program</span></div><div className="hero-metric"><small>OUTPUT PERIOD</small><strong>{Number(production.output || 0).toLocaleString()} <em>pcs</em></strong><span>{periodLabel} · Target {workOrder?.targetQty?.toLocaleString() || '—'} pcs</span></div></section>
    {hasStatusMessage && <div className={`machine-alarm-reason ${machine.status === 'Maintenance' ? 'maintenance-reason' : machine.status === 'CALCULATE' ? 'calculate-reason' : ''}`} role="status"><strong>{machine.status} reason</strong><span>{statusSummary || 'No reason provided'}{statusReason && statusSummary !== statusReason && <details><summary>Technical details</summary><pre>{statusReason}</pre></details>}</span></div>}
    <div className="detail-stats">{isBalance?<Stat label="Average Speed" value={production.averageRpm == null ? '—' : Math.round(production.averageRpm).toLocaleString()} unit="RPM" trend={periodLabel} icon="bolt"/>:<Stat label="Output" value={Number(production.output || 0).toLocaleString()} unit="pcs" trend={periodLabel} icon="bolt"/>}<Stat label="Pass Rate" value={Number(production.yieldPercent || 0).toFixed(1)} unit="%" trend={`${production.passAttempts || 0} pass attempts`} icon="check"/><Stat label="Avg. Cycle Time" value={production.averageCycleTimeSeconds == null ? '—' : Number(production.averageCycleTimeSeconds).toFixed(1)} unit={production.averageCycleTimeSeconds == null ? '' : 'sec'} trend={periodLabel} icon="clock"/><Stat label="Total Run" value={Number(production.totalAttempts || 0).toLocaleString()} unit="cycles" trend={`${production.failAttempts || 0} fail attempts`} icon="machine"/></div>
    <div className="detail-grid">
      <div className="machine-trend-slot">
        <div className="machine-chart-controls"><div><button aria-pressed={chartMode==='result'} onClick={()=>setChartMode('result')}>Result</button>{isBalance&&<button aria-pressed={chartMode==='parameter'} onClick={()=>setChartMode('parameter')}>Parameter</button>}{isBalance && [['calculate', 'CALCULATE'], ['alarm', 'Alarm'], ['maintenance', 'Maintenance']].map(([mode, label]) => <button key={mode} aria-pressed={chartMode === mode} onClick={() => setChartMode(mode)}>{label}</button>)}</div>{isBalance&&chartMode==='parameter'&&<select value={parameter} onChange={event=>setParameter(event.target.value)}>{measurementOptions.map(([value,label])=><option value={value} key={value}>{label}</option>)}</select>}</div>
        {isBalance && ['calculate', 'alarm', 'maintenance'].includes(chartMode) ? <StatusStatistics key={chartMode} machineId={machineId} status={chartMode.toUpperCase()}/> : chartMode==='result'?<ProductionChart data={dashboard.data?.productionOutput?.items || []} bucket={days === 1 ? 'hour' : 'day'}/>:<ParameterTrendChart data={parameterTrend.data} label={measurementOptions.find(([value])=>value===parameter)?.[1]||parameter} bucket={days===1?'hour':'day'} loading={parameterTrend.loading} error={parameterTrend.error}/>}</div>
      <article className="panel job-panel">
        <SectionHead title="Current Production" sub="Active job information"/>
        <dl>
          <div><dt>Work Order</dt><dd>{live?.machine?.currentWorkOrder || '—'}</dd></div>
          <div><dt>Model</dt><dd>{workOrder?.model || machine.model}</dd></div>
          <div><dt>Latest Part No.</dt><dd>{workOrder?.partNo || '—'}</dd></div>
          <div><dt>Latest Part Name</dt><dd>{workOrder?.partName || '—'}</dd></div>
          <div><dt>Operator ID</dt><dd>{live?.machine?.currentOperatorId || '—'}</dd></div>
          <div><dt>Target</dt><dd>{workOrder?.targetQty?.toLocaleString() || '—'}</dd></div>
          <div><dt>Actual</dt><dd>{workOrder?.actualQty?.toLocaleString() || machine.output.toLocaleString()}</dd></div>
          <div><dt>Status</dt><dd>{workOrder?.status || machine.status}</dd></div>
          <div><dt>Latest Serial Number</dt><dd>{workOrder?.latestSerialNumber || '—'}</dd></div>
          <div><dt>Latest Result</dt><dd>{formatDateTime(workOrder?.latestResultAt)}</dd></div>
        </dl>
        {workOrder && <div className="job-progress"><span>Work order progress <b>{workOrder.actualQty.toLocaleString()} / {workOrder.targetQty.toLocaleString()} pcs</b></span><i><b style={{ width: `${Math.min(100, workOrder.progressPercent)}%` }}/></i><small>{Number(workOrder.progressPercent).toFixed(1)}% completed</small></div>}
        <button className="production-history-link" onClick={() => navigate(`/${systemKey}/machine/${encodeURIComponent(machineId)}/production-history`)}>Work Order &amp; Operator History <Icon name="chev" size={16}/></button>
      </article>
    </div>
    <section className="panel history"><div className="history-head"><div><h2>Machine Activity & Production History</h2><p>Latest 5 production results from this machine</p></div><button className="view-full-history" onClick={() => navigate(`/${systemKey}/machine/${encodeURIComponent(machineId)}/results`)}>View Full History <Icon name="chev" size={15}/></button></div>{results.error && <div className="api-inline-error">{results.error}</div>}{results.loading && !results.data ? <div className="api-loading">Loading production history...</div> : <LogTable rows={rows} detailed onOpenRecord={eventId => navigate(`/${systemKey}/record/${eventId}`)}/>}</section>
  </>
}

export default MachineDetail
