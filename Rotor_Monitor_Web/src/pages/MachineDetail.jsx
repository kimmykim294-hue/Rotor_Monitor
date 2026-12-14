import './MachineDetail.css'
import { usePageState } from '../hooks/usePageState.js'
import { useMemo, useState } from 'react'
import { PageTitle, Icon, Stat, SectionHead, LogTable } from '../components/Dashboard.jsx'
import ProductionChart from '../components/ProductionResultsChart.jsx'
import { formatDateTime, formatOpCycleTime, rotorApi, toLogRow } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import ParameterTrendChart from '../components/ParameterTrendChart.jsx'
import MachineLocation from '../components/MachineLocation.jsx'
import StatusStatistics from '../components/StatusStatistics.jsx'
import { effectiveMachineStatus, summarizeAlarmReason } from '../utils/machineStatus.js'
import { utcPeriod } from '../utils/productionPeriod.js'
import { systems } from '../data/dashboardData.js'

function ProcessHistory({ machineId }) {
  const [page, setPage] = useState(1)
  return <ProcessHistoryPage key={`${machineId}:${page}`} machineId={machineId} page={page} setPage={setPage}/>
}

function ProcessHistoryPage({ machineId, page, setPage }) {
  const resource = useApiResource(options => rotorApi.machineProcessHistory(machineId, page, options), [machineId, page])
  const label = type => type === 'ACTIVE_BALANCE' ? 'Balance' : 'Insert'
  const total = resource.data?.total ?? 0
  const totalPages = Math.max(1, resource.data?.totalPages ?? 1)
  const items = resource.data?.items ?? []
  return <section className="panel process-history-panel" aria-busy={resource.loading}><header className="process-history-heading"><div className="process-history-title"><span className="process-history-icon"><Icon name="clock" size={18}/></span><div><h3>Process changes <span className="process-history-count">{total.toLocaleString()}</span></h3><p>Assignment history of this computer</p></div></div><span>20 per page</span></header>
    {resource.error && <p role="alert">{resource.error}</p>}
    {resource.loading ? <p role="status">Loading...</p> : !resource.error && <div className="process-history-list">{items.map(item => <div className="process-history-row" key={item.id}><span className={`process-history-marker ${item.processType === 'ACTIVE_BALANCE' ? 'is-balance' : 'is-insert'}`}><i/></span><div className="process-history-transition"><span className={`process-history-type ${item.previousProcessType === 'ACTIVE_BALANCE' ? 'is-balance' : 'is-insert'}`}>{label(item.previousProcessType)}</span><span className="process-history-arrow" aria-label="changed to">→</span><span className={`process-history-type ${item.processType === 'ACTIVE_BALANCE' ? 'is-balance' : 'is-insert'}`}>{label(item.processType)}</span></div><time dateTime={item.changedAt}>{formatDateTime(item.changedAt)}</time></div>)}
      {!items.length && <div className="process-history-empty"><span><Icon name="clock" size={22}/></span><div><strong>No process changes yet</strong><p>Changes between Balance and Insert will appear here.</p></div></div>}</div>}
    <nav className="process-history-pagination" aria-label="Process changes pagination"><span aria-live="polite">{resource.loading ? 'Loading page…' : resource.error ? `Page ${page}` : `Showing ${items.length ? (page - 1) * 20 + 1 : 0}–${items.length ? (page - 1) * 20 + items.length : 0} of ${total.toLocaleString()}`}</span><div><button type="button" disabled={page <= 1 || resource.loading} onClick={() => setPage(value => value - 1)}>Previous</button><span>Page <strong>{page}</strong> of <strong>{totalPages}</strong></span><button type="button" disabled={page >= totalPages || resource.loading || !!resource.error} onClick={() => setPage(value => value + 1)}>Next</button></div></nav>
  </section>
}

const measurementOptions = [
  ['P1_mass', 'P1 Mass'], ['P1_Phase', 'P1 Phase'], ['P2_mass', 'P2 Mass'], ['P2_Phase', 'P2 Phase'],
  ['ST_mass', 'ST Mass'], ['ST_Phase', 'ST Phase'], ['Vib1', 'Vibration 1'], ['Vib_p1', 'Vibration P1'],
  ['Vib2', 'Vibration 2'], ['Vib_p2', 'Vibration P2'], ['RPM_Ref', 'RPM Reference'],
  ['RPM_Max', 'RPM Maximum'], ['RPM_Min', 'RPM Minimum'],
]

function OperatorCycleStat({ machineId, period, days }) {
  const resource = useApiResource(options => rotorApi.machineOpCycleTime(machineId, {
    from: period.from, to: period.to, processType: period.processType,
  }, options), [machineId, days, period.processType])
  const data = resource.data
  const note = resource.error
    ? 'Refresh to try again'
    : resource.loading && !data
      ? 'Calculating…'
      : data?.measuredSamples
        ? `${data.measuredSamples.toLocaleString()} of ${data.eligibleSamples.toLocaleString()} intervals used`
        : 'No measurable Online intervals'

  return <article className="stat machine-op-cycle-stat" aria-busy={resource.loading}>
    <div className="stat-icon"><Icon name="clock"/></div>
    <div>
      <span>Avg. OP Cycle Time</span>
      <strong>{formatOpCycleTime(data?.averageSeconds)}</strong>
      <p>{note}</p>
    </div>
    <button type="button" className="machine-op-cycle-refresh" disabled={resource.loading}
      onClick={resource.reload} aria-label="Refresh average OP cycle time" title="Refresh average OP cycle time">
      <Icon name="refresh" size={15}/>
    </button>
  </article>
}

function WorkOrderCycleTime({ machineId, workOrder, processType }) {
  const resource = useApiResource(options => workOrder
    ? rotorApi.machineOpCycleTime(machineId, { processType, workOrder }, options)
    : Promise.resolve(null), [machineId, workOrder, processType])
  const data = resource.data
  return <div>
    <dt>Avg. OP cycle time · This WO</dt>
    <dd title={data ? `${data.measuredSamples} of ${data.eligibleSamples} intervals used on this machine` : undefined}>
      {workOrder && resource.loading ? 'Calculating…' : formatOpCycleTime(data?.averageSeconds)}
      {resource.error && <button type="button" className="work-order-cycle-retry" onClick={resource.reload}>Retry</button>}
    </dd>
  </div>
}

function MachineDetailContent({ machineId, system, systemKey, goBack, revision, liveState: eventState, statusNow, days, setDays, selectProcess }) {
  const [showProcessHistory, setShowProcessHistory] = usePageState('pages/MachineDetail.jsx:showProcessHistory', false)
  const [chartMode, setChartMode] = usePageState('pages/MachineDetail.jsx:chartMode', 'result')
  const [parameter, setParameter] = usePageState('pages/MachineDetail.jsx:parameter', 'RPM_Ref')
  const isBalance = systemKey === 'balance'
  const period = useMemo(() => ({ ...utcPeriod(days), processType: system.processType, summary:true }), [days, system.processType, revision])
  const dashboard = useApiResource(options => rotorApi.machineDashboard(machineId, period, options), [machineId, days, system.processType], revision)
  const results = useApiResource(options => rotorApi.machineResults(machineId, { page: 1, includeTotal: false, includeTestCycleTime: false, pageSize: 5, ...period }, options), [machineId, days, system.processType], revision)
  const parameterTrend = useApiResource(options => isBalance && chartMode === 'parameter' ? rotorApi.machineParameterTrend(machineId, { ...period, parameter, bucket: days === 1 ? 'hour' : 'day' }, options) : Promise.resolve(null), [isBalance, machineId, days, chartMode, parameter], revision)

  if (dashboard.loading && !dashboard.data) return <><PageTitle system={system} title={machineId} sub="Loading machine dashboard" back={goBack} showActions={false}/><div className="api-loading">Loading machine data...</div></>
  if (!dashboard.data) return <><PageTitle system={system} title={machineId} sub="Machine dashboard" back={goBack} showActions={false}/><div className="wo-empty"><h2>Machine data unavailable</h2><p>{dashboard.error || 'Machine not found'}</p></div></>

  const live = dashboard.data?.summary
  const liveState = eventState && Date.parse(eventState.lastHeartbeatAt) >= Date.parse(live.machine.lastHeartbeatAt || 0) ? eventState : null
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
  const currentProcess = liveState?.processType || live.machine.currentProcessType
  const currentIsBalance = currentProcess === 'ACTIVE_BALANCE'
  const currentLabel = currentProcess ? (currentIsBalance ? 'Balance' : 'Insert') : 'Unknown'
  const viewingCurrent = currentProcess === system.processType
  const deviceName = live.machine.deviceName?.trim()
  const machineVersion = live.machine.machineVersion?.trim()

  return <div className="machine-detail-view">
    {dashboard.error && dashboard.data && <div className="api-inline-error" role="status">Unable to update production data. Showing the last loaded values. {dashboard.error}</div>}
    <section className="machine-profile" aria-label="Machine overview">
      <div className="machine-title-row">
        <div className="machine-profile-identity">
          <div className="machine-profile-art" aria-hidden="true"><Icon name="machine" size={32}/></div>
          <div>
            <PageTitle system={system} title={machine.name} sub={<>
              <span>{deviceName || machine.id}</span>
              {machineVersion && <span className="machine-profile-version" title={`Machine version ${machineVersion}`}>v{machineVersion}</span>}
            </>} back={goBack} showActions={!isBalance}/>
            <span className="machine-profile-status" data-state={machine.status}><i/>{machine.status}</span>
            {deviceName && deviceName !== machine.id && <span className="machine-profile-id">M/C ID {machine.id}</span>}
          </div>
        </div>
        <MachineLocation key={machineId} machineId={machineId} location={live.machine.location} onSaved={location => dashboard.updateData(current => ({ ...current, summary: { ...current.summary, machine: { ...current.summary.machine, location } } }))}/>
      </div>
      <dl className="machine-profile-facts">
        <div><dt>Group / station / line</dt><dd>{live.machine.groupName || '—'}</dd><dd>{live.machine.stationName || '—'} · {live.machine.lineName || '—'}</dd></div>
        <div><dt>Output · {periodLabel}</dt><dd>{Number(production.output || 0).toLocaleString()} <small>pcs</small></dd><dd>PASS output across all work orders</dd></div>
      </dl>
    </section>
    <section className="mc-process-toolbar" aria-label="Machine process selection">
      <div className="mc-assignment"><span className={`mc-assignment-badge ${currentIsBalance ? 'is-balance' : 'is-insert'}`}><i/>Current process: {currentLabel}</span>{machine.status === 'Offline' && <small>Last known</small>}</div>
      <div className="mc-view-controls"><span className="mc-view-label">View data</span><div className="mc-process-switch" role="group" aria-label="Machine process">{[['balance', 'Balance'], ['magnet', 'Insert']].map(([key, label]) => <button type="button" key={key} className={key === 'balance' ? 'is-balance' : 'is-insert'} aria-pressed={systemKey === key} onClick={() => selectProcess(key)}>{label}</button>)}</div>{!viewingCurrent && <span className="mc-history-hint">Historical view</span>}</div>
      <button type="button" className="mc-history-button" aria-expanded={showProcessHistory} aria-controls="machine-process-history" onClick={() => setShowProcessHistory(!showProcessHistory)}><Icon name="clock" size={14}/>Process history<Icon name="chev" size={12}/></button>
    </section>
    {showProcessHistory && <div id="machine-process-history" className="machine-process-history"><ProcessHistory machineId={machineId}/></div>}
    <section className="overview-period machine-period"><div><strong>Production period</strong><p>{period.from.slice(0, 10)} — {period.to.slice(0, 10)} · Machine status is live</p></div><div role="group" aria-label="Machine production period">{[[1, 'Today'], [7, 'Last 7 days'], [30, 'Last 30 days']].map(([value, label]) => <button key={value} aria-pressed={days === value} onClick={() => setDays(value)}>{label}</button>)}</div></section>
    {hasStatusMessage && <div className={`machine-alarm-reason ${machine.status === 'Maintenance' ? 'maintenance-reason' : machine.status === 'CALCULATE' ? 'calculate-reason' : ''}`} role="status"><strong>{machine.status} reason</strong><span>{statusSummary || 'No reason provided'}{statusReason && statusSummary !== statusReason && <details><summary>Technical details</summary><pre>{statusReason}</pre></details>}</span></div>}
    <div className="detail-stats">{isBalance?<Stat label="Average Speed" value={production.averageRpm == null ? '—' : Math.round(production.averageRpm).toLocaleString()} unit="RPM" trend={periodLabel} icon="bolt"/>:<Stat label="Output" value={Number(production.output || 0).toLocaleString()} unit="pcs" trend={periodLabel} icon="bolt"/>}<Stat label="Pass Rate" value={Number(production.yieldPercent || 0).toFixed(1)} unit="%" trend={`${production.passAttempts || 0} pass attempts`} icon="check"/><OperatorCycleStat machineId={machineId} period={period} days={days}/><Stat label="Total Run" value={Number(production.totalAttempts || 0).toLocaleString()} unit="cycles" trend={`${production.failAttempts || 0} fail attempts`} icon="machine"/></div>
    <div className="detail-grid">
      <div className="machine-trend-slot">
        <div className="machine-chart-controls"><div><button aria-pressed={chartMode==='result'} onClick={()=>setChartMode('result')}>Result</button>{isBalance&&<button aria-pressed={chartMode==='parameter'} onClick={()=>setChartMode('parameter')}>Parameter</button>}{isBalance && [['calculate', 'CALCULATE'], ['alarm', 'Alarm'], ['maintenance', 'Maintenance']].map(([mode, label]) => <button key={mode} aria-pressed={chartMode === mode} onClick={() => setChartMode(mode)}>{label}</button>)}</div>{isBalance&&chartMode==='parameter'&&<select value={parameter} onChange={event=>setParameter(event.target.value)}>{measurementOptions.map(([value,label])=><option value={value} key={value}>{label}</option>)}</select>}</div>
        {isBalance && ['calculate', 'alarm', 'maintenance'].includes(chartMode) ? <StatusStatistics key={chartMode} machineId={machineId} status={chartMode.toUpperCase()}/> : chartMode==='result'?<ProductionChart key={`${machineId}:${system.processType}:${days}`} data={dashboard.data?.productionOutput?.items || []} bucket={days === 1 ? 'hour' : 'day'} operatorPreview machineId={machineId} processType={system.processType} periodFrom={dashboard.data?.productionOutput?.period?.from ?? period.from} periodTo={dashboard.data?.productionOutput?.period?.to ?? period.to}/>:<ParameterTrendChart data={parameterTrend.data} label={measurementOptions.find(([value])=>value===parameter)?.[1]||parameter} bucket={days===1?'hour':'day'} loading={parameterTrend.loading} error={parameterTrend.error}/>}</div>
      <article className="panel job-panel">
        <SectionHead title={live.machine.hasCurrentProduction && (liveState?.processType || live.machine.currentProcessType) === system.processType ? 'Current Production' : 'Latest Production'} sub={`${isBalance ? 'Balance' : 'Insert'} job information`}/>
        <dl>
          <div><dt>Work Order</dt><dd>{live?.machine?.currentWorkOrder || '—'}</dd></div>
          <div><dt>Model</dt><dd>{workOrder?.model || machine.model}</dd></div>
          <div><dt>Latest Part No.</dt><dd>{workOrder?.partNo || '—'}</dd></div>
          <div><dt>Latest Part Name</dt><dd>{workOrder?.partName || '—'}</dd></div>
          <div><dt>Operator ID</dt><dd>{live?.machine?.currentOperatorId || '—'}</dd></div>
          <div><dt>Part target</dt><dd>{workOrder?.partTargetQty?.toLocaleString() ?? '—'}</dd></div>
          <div><dt>Part PASS</dt><dd>{workOrder?.partActualQty?.toLocaleString() ?? '—'}</dd></div>
          <div><dt>Status</dt><dd>{workOrder?.status || machine.status}</dd></div>
          <div><dt>Latest Serial Number</dt><dd>{workOrder?.latestSerialNumber || '—'}</dd></div>
          <div><dt>Latest Result</dt><dd>{formatDateTime(workOrder?.latestResultAt)}</dd></div>
          <WorkOrderCycleTime machineId={machineId} workOrder={live.machine.currentWorkOrder} processType={system.processType}/>
        </dl>
        {workOrder && <div className="job-progress">
          <span>Part progress <b>{workOrder.partActualQty?.toLocaleString() ?? '—'} / {workOrder.partTargetQty?.toLocaleString() ?? '—'} pcs</b></span>
          {workOrder.partTargetQty > 0 && workOrder.partActualQty != null ? <>
            <i><b style={{ width: `${Math.min(100, workOrder.partActualQty * 100 / workOrder.partTargetQty)}%` }}/></i>
            <small>{(workOrder.partActualQty * 100 / workOrder.partTargetQty).toFixed(1)}% completed</small>
          </> : <small>{workOrder.partTargetError ?? (workOrder.partTargetQty === 0 ? 'Part target is 0' : workOrder.partNo ? 'No valid planQty for this Part No in WO detail' : 'Waiting for Part No')}</small>}
        </div>}
        <button className="production-history-link" onClick={() => navigate(`/${systemKey}/machine/${encodeURIComponent(machineId)}/production-history`)}>Work Order &amp; Operator History <Icon name="chev" size={16}/></button>
      </article>
    </div>
    <section className="panel history"><div className="history-head"><div><h2>Machine Activity & Production History</h2><p>Latest 5 production results from this machine</p></div><button className="view-full-history" onClick={() => navigate(`/${systemKey}/machine/${encodeURIComponent(machineId)}/results`)}>View Full History <Icon name="chev" size={15}/></button></div>{results.error && <div className="api-inline-error">{results.error}</div>}{results.loading && !results.data ? <div className="api-loading">Loading production history...</div> : <LogTable rows={rows} detailed showOpCycleTime showTestCycleTime={false} onOpenRecord={eventId => navigate(`/${systemKey}/record/${eventId}`)}/>}</section>
  </div>
}

export default function MachineDetail(props) {
  const [selectedProcess, selectProcess] = usePageState('pages/MachineDetail.jsx:selectedProcess', props.systemKey)
  const [days, setDays] = usePageState('pages/MachineDetail.jsx:days', 1)
  // Remount the process view so a late response cannot display the other process's data.
  return <MachineDetailContent {...props} key={`${props.machineId}:${selectedProcess}`} systemKey={selectedProcess} system={systems[selectedProcess]} days={days} setDays={setDays} selectProcess={selectProcess}/>
}
