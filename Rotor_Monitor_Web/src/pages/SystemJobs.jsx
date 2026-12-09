import { useEffect, useState } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { Icon } from '../components/Dashboard.jsx'
import './SystemJobs.css'
import './SystemJobs.polish.css'

const emptyPage = { page: 1, pageSize: 10, totalItems: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false }

export default function SystemJobs() {
  const [refresh, setRefresh] = useState(0)
  const [jobPage, setJobPage] = useState(1)
  const [jobPageSize, setJobPageSize] = useState(10)
  const [showPlanning, setShowPlanning] = useState(false)
  const [planningPage, setPlanningPage] = useState(1)
  const [planningPageSize, setPlanningPageSize] = useState(10)
  const [showDatabase, setShowDatabase] = useState(false)
  const [showMesFailures, setShowMesFailures] = useState(false)
  const [showIncompleteProduction, setShowIncompleteProduction] = useState(false)
  const [showPlanningPreparation, setShowPlanningPreparation] = useState(false)
  const resource = useApiResource(options => rotorApi.systemJobs({ jobPage, jobPageSize,
    includePlanningRuns: showPlanning, planningPage, planningPageSize }, options),
    [jobPage, jobPageSize, showPlanning, planningPage, planningPageSize], refresh)
  useEffect(() => {
    const timer = window.setInterval(() => setRefresh(value => value + 1), 30000)
    return () => window.clearInterval(timer)
  }, [])
  const data = resource.data
  const jobs = data?.jobs || []
  const healthy = data?.jobSummary?.healthy ?? jobs.filter(job => job.status === 'HEALTHY').length
  const totalJobs = data?.jobSummary?.total ?? jobs.length
  const attention = data?.jobSummary?.attention ?? totalJobs - healthy
  const jobsPage = data?.jobsPagination || emptyPage
  const planning = data?.planningPagination || emptyPage
  const mesFailures = (data?.queues || []).find(queue => queue.queueName === 'MES_DELIVERY_FAILED')
  const incompleteProduction = (data?.queues || []).find(queue => queue.queueName === 'PRODUCTION_DATA_INCOMPLETE')
  const planningActive = (data?.queues || []).find(queue => queue.queueName === 'PLANNING_ACTIVE')
  const planningRetry = (data?.queues || []).find(queue => queue.queueName === 'PLANNING_RETRY')
  const planningAttention = (data?.queues || []).find(queue => queue.queueName === 'PLANNING_ATTENTION')
  const planningTotal = (planningActive?.pendingCount || 0) + (planningRetry?.pendingCount || 0) + (planningAttention?.pendingCount || 0)
  const visibleQueues = (data?.queues || []).filter(queue => queue.queueName === 'MES_DELIVERY')
  return <div className="jobs-page">
    <section className="jobs-head"><div><span>SYSTEM / OPERATIONS</span><h1>System Jobs</h1><p>Worker heartbeat, latest execution and production queue pressure.</p></div><div className="jobs-head-actions"><small>Auto refresh every 30 seconds</small><button onClick={() => setRefresh(value => value + 1)}><Icon name="refresh" size={17}/>Refresh</button></div></section>
    {resource.error && <div className="jobs-error">{resource.error}<button onClick={resource.reload}>Retry</button></div>}
    <section className="jobs-overview" onClick={event => { if (event.target.closest('.jobs-planning-card')) setShowPlanningPreparation(value => !value) }}>
      <article className="jobs-workers-card"><div className="jobs-card-icon"><Icon name="check" size={19}/></div><div><span>Workers online</span><strong>{healthy}<small> / {totalJobs}</small></strong><em className="healthy">Healthy</em></div></article>
      <article className={attention ? 'jobs-attention-card' : 'jobs-clear-card'}><div className="jobs-card-icon"><Icon name="bell" size={19}/></div><div><span>Need attention</span><strong>{attention}</strong><em className={attention ? 'attention' : 'healthy'}>{attention ? 'Check workers' : 'All clear'}</em></div></article>
      {visibleQueues.map(queue => <article className={`${queue.pendingCount > 0 ? 'queue-pending' : 'queue-clear'} ${queue.queueName === 'MES_DELIVERY' ? 'jobs-mes-card' : 'jobs-planning-card'}`} key={queue.queueName}><div className="jobs-card-icon"><Icon name={queue.queueName === 'MES_DELIVERY' ? 'link' : 'calendar'} size={19}/></div><div><span>{queue.queueName.replaceAll('_', ' ')}</span><strong>{queue.pendingCount.toLocaleString()}</strong><em>{queue.pendingCount ? 'Pending items' : 'Queue clear'}</em><small>Oldest: {queue.oldestAt ? formatDateTime(queue.oldestAt) : 'None'}</small></div></article>)}
      <article className={`${planningAttention?.pendingCount ? 'queue-pending' : 'queue-clear'} jobs-planning-card`}><div className="jobs-card-icon"><Icon name="calendar" size={19}/></div><div><span>Planning preparation</span><strong>{planningTotal.toLocaleString()}</strong><em>{planningAttention?.pendingCount ? `${planningAttention.pendingCount} need attention` : 'Preparation queue'}</em><small>Preparing {(planningActive?.pendingCount || 0).toLocaleString()} · Retry {(planningRetry?.pendingCount || 0).toLocaleString()}</small></div></article>
      <button type="button" className={`jobs-failure-card ${mesFailures?.pendingCount ? 'has-items' : ''}`} onClick={() => setShowMesFailures(value => !value)}><div className="jobs-card-icon"><Icon name="bell" size={19}/></div><div><span>MES delivery failures</span><strong>{(mesFailures?.pendingCount || 0).toLocaleString()}</strong><em>{mesFailures?.pendingCount ? 'Requires attention' : 'No failures'}</em><small>Oldest: {mesFailures?.oldestAt ? formatDateTime(mesFailures.oldestAt) : 'None'}</small></div></button>
      <button type="button" className={`jobs-failure-card jobs-incomplete-card ${incompleteProduction?.pendingCount ? 'has-items' : ''}`} onClick={() => setShowIncompleteProduction(value => !value)}><div className="jobs-card-icon"><Icon name="list" size={19}/></div><div><span>Production data incomplete</span><strong>{(incompleteProduction?.pendingCount || 0).toLocaleString()}</strong><em>{incompleteProduction?.pendingCount ? 'Incomplete WOs' : 'All complete'}</em><small>Production received · data missing</small></div></button>
    </section>
    {showMesFailures && <MesDeliveryFailures onClose={() => setShowMesFailures(false)}/>} 
    {showIncompleteProduction && <IncompleteProductionData onClose={() => setShowIncompleteProduction(false)}/>} 
    {showPlanningPreparation && <PlanningPreparationDetails onClose={() => setShowPlanningPreparation(false)}/>} 
    <section className="jobs-panel"><div className="jobs-panel-head"><div><h2>Worker health</h2><p>Live heartbeat and latest execution for each background worker.</p></div><span>{healthy} healthy · {attention} attention</span></div><div className="jobs-table"><table><thead><tr><th>JOB</th><th>STATUS</th><th>HEARTBEAT</th><th>LAST SUCCESS</th><th>DURATION</th><th>PROCESSED</th><th>FAILURES</th><th>DETAIL</th></tr></thead><tbody>{jobs.map(job => <tr key={job.jobName}><td className="job-name"><strong>{job.jobName}</strong><small>{job.instanceId}</small></td><td><span className={`job-status ${job.status.toLowerCase()}`}><i/>{job.status}</span></td><td>{formatDateTime(job.lastHeartbeatAt)}</td><td>{formatDateTime(job.lastSucceededAt)}</td><td>{job.lastDurationMs == null ? '—' : `${job.lastDurationMs.toLocaleString()} ms`}</td><td className="job-number">{job.lastProcessedCount.toLocaleString()}</td><td className={`job-number ${job.consecutiveFailures ? 'has-failures' : ''}`}>{job.consecutiveFailures}</td><td className="job-detail">{job.lastError || '—'}</td></tr>)}</tbody></table></div><JobsPagination value={jobsPage} setPage={setJobPage} setPageSize={value => { setJobPage(1); setJobPageSize(value) }}/></section>
    {!showPlanning ? <button className="planning-history-link" onClick={() => setShowPlanning(true)}><Icon name="calendar" size={18}/><span><strong>Planning run history</strong><small>Open synchronization history and execution details</small></span><Icon name="chev" size={16}/></button> : <section className="jobs-panel"><div className="jobs-panel-head"><div><h2>Planning run history</h2><p>Synchronization runs are loaded only while this section is open.</p></div><button className="planning-close" onClick={() => setShowPlanning(false)}>Close</button></div><div className="jobs-table"><table><thead><tr><th>TYPE</th><th>STATUS</th><th>STARTED</th><th>DURATION</th><th>SCHEDULES</th><th>DISCOVERED</th><th>DETAIL</th></tr></thead><tbody>{(data?.recentPlanningRuns || []).map((run, index) => <tr key={`${run.type}-${run.startedAt}-${index}`}><td>{run.type}</td><td><span className={`job-status ${run.status.toLowerCase()}`}>{run.status}</span></td><td>{formatDateTime(run.startedAt)}</td><td>{run.completedAt ? `${Math.max(0, new Date(run.completedAt) - new Date(run.startedAt)).toLocaleString()} ms` : 'Running'}</td><td>{run.scheduleCount}</td><td>{run.preparedCount}</td><td className="job-detail">{run.error || '—'}</td></tr>)}</tbody></table></div><JobsPagination value={planning} setPage={setPlanningPage} setPageSize={value => { setPlanningPage(1); setPlanningPageSize(value) }}/></section>}
    {!showDatabase ? <button className="planning-history-link database-monitor-link" onClick={() => setShowDatabase(true)}><Icon name="grid" size={18}/><span><strong>Database monitor</strong><small>Open database growth, storage usage and table statistics</small></span><Icon name="chev" size={16}/></button> : <DatabaseMonitor onClose={() => setShowDatabase(false)}/>} 
  </div>
}

function PlanningPreparationDetails({ onClose }) {
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [category, setCategory] = useState('ALL')
  const [refresh, setRefresh] = useState(0)
  const resource = useApiResource(options => rotorApi.planningPreparation({ page, pageSize, category }, options), [page, pageSize, category], refresh)
  const data = resource.data
  return <section className="jobs-panel planning-preparation-panel">
    <div className="jobs-panel-head"><div><h2>Latest planning sync issues</h2><p>{data?.syncRun ? `${data.syncRun.type} sync started ${formatDateTime(data.syncRun.startedAt)} · ${data.syncRun.scheduleCount.toLocaleString()} schedules received` : 'Problems are scoped to the latest completed planning synchronization.'}</p></div><div className="database-actions"><button onClick={() => setRefresh(value => value + 1)}>Refresh</button><button className="planning-close" onClick={onClose}>Close</button></div></div>
    <div className="planning-detail-filter"><label>Show<select value={category} onChange={event => { setPage(1); setCategory(event.target.value) }}><option value="ALL">All pending</option><option value="ACTIVE">Preparing</option><option value="RETRY">Retry pending</option><option value="ATTENTION">Needs attention</option></select></label></div>
    {resource.error ? <div className="database-error">{resource.error}</div> : !data ? <div className="database-loading">Loading planning preparation...</div> : <>
      <div className="jobs-table planning-detail-table"><table><thead><tr><th>PRODUCTION DATE</th><th>WORK ORDER</th><th>MODEL / LINE</th><th>SOURCE</th><th>STATUS</th><th>ATTEMPTS</th><th>NEXT RETRY</th><th>DETAIL</th></tr></thead><tbody>{data.items.length === 0 ? <tr><td className="mes-empty" colSpan="8">No preparation issues were found in the latest completed sync.</td></tr> : data.items.map(item => <tr key={item.id}><td>{formatDateTime(item.productionDate)}</td><td><strong>{item.workOrder}</strong></td><td><strong>{item.model}</strong><small>{item.lineCode}</small></td><td>{item.sourceType === 'MACHINE_FALLBACK' ? 'Machine fallback' : 'Planning'}</td><td><span className={`planning-state ${item.status.toLowerCase()}`}>{item.status.replaceAll('_', ' ')}</span></td><td>{item.attemptCount}</td><td>{item.nextRetryAt ? formatDateTime(item.nextRetryAt) : '—'}</td><td className="job-detail">{item.lastError || 'Waiting for worker'}</td></tr>)}</tbody></table></div>
      <JobsPagination value={data.pagination || emptyPage} setPage={setPage} setPageSize={value => { setPage(1); setPageSize(value) }}/>
    </>}
  </section>
}

function IncompleteProductionData({ onClose }) {
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [refresh, setRefresh] = useState(0)
  const resource = useApiResource(options => rotorApi.incompleteProductionData({ page, pageSize }, options), [page, pageSize], refresh)
  const data = resource.data
  return <section className="jobs-panel incomplete-production-panel">
    <div className="jobs-panel-head"><div><h2>Production data incomplete</h2><p>Only work orders with production already received and incomplete part or target data.</p></div><div className="database-actions"><button onClick={() => setRefresh(value => value + 1)}>Refresh</button><button className="planning-close" onClick={onClose}>Close</button></div></div>
    {resource.error ? <div className="database-error">{resource.error}</div> : !data ? <div className="database-loading">Loading incomplete work orders...</div> : <>
      <div className="jobs-table incomplete-production-table"><table><thead><tr><th>FIRST RECEIVED</th><th>WORK ORDER</th><th>MODEL</th><th>KNOWN PARTS</th><th>MISSING DATA</th><th>LAST ERROR</th></tr></thead><tbody>{data.items.length === 0 ? <tr><td className="mes-empty" colSpan="6">All produced work orders have complete part and target data.</td></tr> : data.items.map(item => <tr key={item.workOrderId}><td>{formatDateTime(item.firstResultAt)}</td><td><strong>{item.workOrder}</strong></td><td>{item.model}</td><td>{item.partNumbers || '—'}</td><td><div className="missing-data-list">{item.missingPartNo && <span>Part No</span>}{item.missingPartName && <span>Part Name</span>}{item.missingWoTarget && <span>WO Target</span>}{item.missingPartTarget && <span>Part Target</span>}</div></td><td className="job-detail">{item.lastError || 'Waiting for preparation'}</td></tr>)}</tbody></table></div>
      <JobsPagination value={data.pagination || emptyPage} setPage={setPage} setPageSize={value => { setPage(1); setPageSize(value) }}/>
    </>}
  </section>
}

function MesDeliveryFailures({ onClose }) {
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [refresh, setRefresh] = useState(0)
  const resource = useApiResource(options => rotorApi.mesDeliveryFailures({ page, pageSize }, options), [page, pageSize], refresh)
  const data = resource.data
  return <section className="jobs-panel mes-failures-panel">
    <div className="jobs-panel-head"><div><h2>MES delivery failures</h2><p>Results that could not be delivered or require operator review.</p></div><div className="database-actions"><button onClick={() => setRefresh(value => value + 1)}>Refresh</button><button className="planning-close" onClick={onClose}>Close</button></div></div>
    {resource.error ? <div className="database-error">{resource.error}</div> : !data ? <div className="database-loading">Loading MES delivery failures...</div> : <>
      <div className="jobs-table mes-failures-table"><table><thead><tr><th>UPDATED</th><th>WORK ORDER</th><th>SERIAL / PART</th><th>PROCESS</th><th>RESULT</th><th>STATUS</th><th>ATTEMPTS</th><th>DETAIL</th></tr></thead><tbody>{data.items.length === 0 ? <tr><td className="mes-empty" colSpan="8">No MES delivery failures require attention.</td></tr> : data.items.map(item => <tr key={item.resultId}><td>{formatDateTime(item.updatedAt)}</td><td><strong>{item.workOrder}</strong></td><td><strong>{item.serialNumber}</strong><small>{item.partNo}</small></td><td>{processLabel(item.process)}</td><td>{item.result}</td><td><span className={`mes-failure-state ${item.state.toLowerCase()}`}>{failureStateLabel(item.state)}</span></td><td>{item.attempts}</td><td className="job-detail">{item.detail || '—'}</td></tr>)}</tbody></table></div>
      <JobsPagination value={data.pagination || emptyPage} setPage={setPage} setPageSize={value => { setPage(1); setPageSize(value) }}/>
    </>}
  </section>
}

function failureStateLabel(state) {
  return { GROUP_NOT_FOUND: 'Group not found', SEND_FAILED: 'Send failed', NEEDS_REVIEW: 'Needs review', UNVERIFIED: 'Unverified' }[state] || state
}

function processLabel(process) {
  return process === 'ACTIVE_BALANCE' ? 'Active Balance' : process === 'AUTO_INSERT_MAGNET_RUBBER' ? 'Auto Insert Magnet / Rubber' : process
}

function DatabaseMonitor({ onClose }) {
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [sort, setSort] = useState('size')
  const [refresh, setRefresh] = useState(0)
  const resource = useApiResource(options => rotorApi.databaseStorage({ page, pageSize, sort }, options), [page, pageSize, sort], refresh)
  const data = resource.data
  const database = data?.database
  return <section className="jobs-panel database-monitor">
    <div className="jobs-panel-head"><div><h2>Database monitor</h2><p>Storage estimates are read from PostgreSQL statistics without scanning every table.</p></div><div className="database-actions"><button onClick={() => setRefresh(value => value + 1)}>Refresh</button><button className="planning-close" onClick={onClose}>Close</button></div></div>
    {resource.error ? <div className="database-error">{resource.error}</div> : !database ? <div className="database-loading">Loading database statistics...</div> : <>
      <div className="database-summary">
        <article><span>Database size</span><strong>{database.displaySize}</strong><small>{database.name}</small></article>
        <article><span>Estimated rows</span><strong>{database.estimatedRows.toLocaleString()}</strong><small>{database.tableCount} tables</small></article>
        <article><span>Table / index</span><strong>{database.tableSize}</strong><small>Indexes {database.indexSize}</small></article>
        <article><span>Growth</span><strong>{data.growth.display24Hours ?? 'Collecting'}</strong><small>24h · 7d {data.growth.display7Days ?? 'collecting'}</small></article>
      </div>
      <div className="database-toolbar"><p>Rows and dead rows are PostgreSQL estimates and may change after ANALYZE.</p><label>Sort by<select value={sort} onChange={event => { setPage(1); setSort(event.target.value) }}><option value="size">Largest size</option><option value="rows">Most rows</option><option value="dead-rows">Most dead rows</option><option value="name">Table name</option></select></label></div>
      <div className="jobs-table database-table"><table><thead><tr><th>TABLE</th><th>EST. ROWS</th><th>DEAD ROWS</th><th>TABLE DATA</th><th>INDEXES</th><th>TOTAL SIZE</th><th>LAST AUTOVACUUM</th></tr></thead><tbody>{(data.tables || []).map(table => <tr key={table.name}><td className="database-table-name">{table.name}</td><td>{table.estimatedRows.toLocaleString()}</td><td className={table.estimatedDeadRows > 0 ? 'database-dead' : ''}>{table.estimatedDeadRows.toLocaleString()}</td><td>{table.tableSize}</td><td>{table.indexSize}</td><td><strong>{table.totalSize}</strong></td><td>{formatDateTime(table.lastAutovacuumAt)}</td></tr>)}</tbody></table></div>
      <JobsPagination value={data.pagination || emptyPage} setPage={setPage} setPageSize={value => { setPage(1); setPageSize(value) }}/>
    </>}
  </section>
}

function JobsPagination({ value, setPage, setPageSize }) {
  const from = value.totalItems === 0 ? 0 : (value.page - 1) * value.pageSize + 1
  const to = Math.min(value.page * value.pageSize, value.totalItems)
  return <div className="jobs-pagination"><span>Showing <strong>{from}–{to}</strong> of <strong>{value.totalItems}</strong></span><label>Rows<select value={value.pageSize} onChange={event => setPageSize(Number(event.target.value))}><option value="10">10</option><option value="20">20</option><option value="50">50</option></select></label><div><button disabled={!value.hasPreviousPage} onClick={() => setPage(value.page - 1)}>Previous</button><span>Page {value.page} of {Math.max(1, value.totalPages)}</span><button disabled={!value.hasNextPage} onClick={() => setPage(value.page + 1)}>Next</button></div></div>
}
