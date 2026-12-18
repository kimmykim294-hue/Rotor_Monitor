import { useVisiblePolling } from '../hooks/useVisiblePolling.js'
import { useEffect, useState } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { Icon } from '../components/Dashboard.jsx'
import { navigate } from '../useRoute.js'
import RouteRecovery from '../components/RouteRecovery.jsx'
import './SystemJobs.css'
import './SystemJobs.polish.css'

const emptyPage = { page: 1, pageSize: 10, totalItems: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false }

export default function SystemJobs({ canManageSettings }) {
  const [refresh, setRefresh] = useState(0)
  const [jobPage, setJobPage] = useState(1)
  const [jobPageSize, setJobPageSize] = useState(10)
  const [showPlanning, setShowPlanning] = useState(false)
  const [planningPage, setPlanningPage] = useState(1)
  const [planningPageSize, setPlanningPageSize] = useState(10)
  const [showDatabase, setShowDatabase] = useState(false)
  const [activePanel, setActivePanel] = useState(() =>
    new URLSearchParams(window.location.search).get('panel') === 'failures' ? 'failures' : null)
  useEffect(() => {
    const open = () => {
      setActivePanel('failures')
      setRefresh(value => value + 1)
      window.scrollTo(0, 0)
    }
    window.addEventListener('rotor:openFailures', open)
    return () => window.removeEventListener('rotor:openFailures', open)
  }, [])
  const togglePanel = panel => setActivePanel(current => current === panel ? null : panel)
  const closePanel = () => setActivePanel(null)
  const resource = useApiResource(options => rotorApi.systemJobs({ jobPage, jobPageSize,
    includePlanningRuns: showPlanning, planningPage, planningPageSize }, options),
    [jobPage, jobPageSize, showPlanning, planningPage, planningPageSize], refresh)
  useVisiblePolling(setRefresh)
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
    <section className="jobs-head"><div><span>SYSTEM / OPERATIONS</span><h1>System Jobs</h1><p>Worker heartbeat, latest execution and production queue pressure.</p></div><div className="jobs-head-actions"><small>Auto refresh every 30 seconds</small>{canManageSettings && <button type="button" onClick={() => navigate('/system-jobs/machine-settings')}><Icon name="settings" size={17}/>Settings</button>}<button onClick={() => setRefresh(value => value + 1)}><Icon name="refresh" size={17}/>Refresh</button></div></section>
    {resource.error && <div className="jobs-error">{resource.error}<button onClick={resource.reload}>Retry</button></div>}
    <section className="jobs-overview">
      <article className="jobs-workers-card"><div className="jobs-card-icon"><Icon name="check" size={19}/></div><div><span>Workers online</span><strong>{healthy}<small> / {totalJobs}</small></strong><em className="healthy">Healthy</em></div></article>
      <article className={attention ? 'jobs-attention-card' : 'jobs-clear-card'}><div className="jobs-card-icon"><Icon name="bell" size={19}/></div><div><span>Need attention</span><strong>{attention}</strong><em className={attention ? 'attention' : 'healthy'}>{attention ? 'Check workers' : 'All clear'}</em></div></article>
      {visibleQueues.map(queue => <button type="button" aria-expanded={activePanel === 'queue'} onClick={() => togglePanel('queue')} className={`jobs-failure-card ${queue.pendingCount > 0 ? 'queue-pending' : 'queue-clear'} ${queue.queueName === 'MES_DELIVERY' ? 'jobs-mes-card' : 'jobs-planning-card'}`} key={queue.queueName}><div className="jobs-card-icon"><Icon name={queue.queueName === 'MES_DELIVERY' ? 'link' : 'calendar'} size={19}/></div><div><span>{queue.queueName.replaceAll('_', ' ')}</span><strong>{queue.pendingCount.toLocaleString()}</strong><em>{queue.pendingCount ? 'Pending items' : 'Queue clear'}</em><small>Oldest: {queue.oldestAt ? formatDateTime(queue.oldestAt) : 'None'}</small></div></button>)}
      <button type="button" aria-expanded={activePanel === 'planning'} onClick={() => togglePanel('planning')} className={`jobs-failure-card ${planningAttention?.pendingCount ? 'queue-pending' : 'queue-clear'} jobs-planning-card`}><div className="jobs-card-icon"><Icon name="calendar" size={19}/></div><div><span>Planning preparation</span><strong>{planningTotal.toLocaleString()}</strong><em>{planningAttention?.pendingCount ? `${planningAttention.pendingCount} need attention` : 'Preparation queue'}</em><small>Preparing {(planningActive?.pendingCount || 0).toLocaleString()} · Retry {(planningRetry?.pendingCount || 0).toLocaleString()}</small></div></button>
      <button type="button" className={`jobs-failure-card ${mesFailures?.pendingCount ? 'has-items' : ''}`} aria-expanded={activePanel === 'failures'} onClick={() => togglePanel('failures')}><div className="jobs-card-icon"><Icon name="bell" size={19}/></div><div><span>MES delivery failures</span><strong>{(mesFailures?.pendingCount || 0).toLocaleString()}</strong><em>{mesFailures?.pendingCount ? 'Requires attention' : 'No failures'}</em><small>Oldest: {mesFailures?.oldestAt ? formatDateTime(mesFailures.oldestAt) : 'None'}</small></div></button>
      <button type="button" className={`jobs-failure-card jobs-incomplete-card ${incompleteProduction?.pendingCount ? 'has-items' : ''}`} aria-expanded={activePanel === 'incomplete'} onClick={() => togglePanel('incomplete')}><div className="jobs-card-icon"><Icon name="list" size={19}/></div><div><span>Production data incomplete</span><strong>{(incompleteProduction?.pendingCount || 0).toLocaleString()}</strong><em>{incompleteProduction?.pendingCount ? 'Incomplete WOs' : 'All complete'}</em><small>Production received · data missing</small></div></button>
    </section>
    {activePanel === 'queue' && <MesDeliveryQueue refresh={refresh} onClose={closePanel}/>}
    {activePanel === 'failures' && <MesDeliveryFailures refresh={refresh} onRefresh={() => setRefresh(value => value + 1)} onClose={closePanel}/>}
    {activePanel === 'incomplete' && <IncompleteProductionData onClose={closePanel}/>}
    {activePanel === 'planning' && <PlanningPreparationDetails onClose={closePanel}/>}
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
  const summary = data?.summary
  return <section className="jobs-panel planning-preparation-panel">
    <div className="jobs-panel-head"><div><h2>Unresolved planning preparation</h2><p>{data?.syncRun ? `Latest ${data.syncRun.type} sync: ${formatDateTime(data.syncRun.startedAt)} · ${data.syncRun.scheduleCount.toLocaleString()} schedules checked` : 'All work orders that are not ready for production.'}</p></div><div className="database-actions"><button onClick={() => setRefresh(value => value + 1)}>Refresh</button><button className="planning-close" onClick={onClose}>Close</button></div></div>
    {summary && <div className="planning-backlog-summary">
      <button className={category === 'ALL' ? 'selected' : ''} onClick={() => { setPage(1); setCategory('ALL') }}><span>All unresolved</span><strong>{summary.total.toLocaleString()}</strong></button>
      <button className={`attention ${category === 'ATTENTION' ? 'selected' : ''}`} onClick={() => { setPage(1); setCategory('ATTENTION') }}><span>Needs attention</span><strong>{summary.attention.toLocaleString()}</strong></button>
      <button className={`retry ${category === 'RETRY' ? 'selected' : ''}`} onClick={() => { setPage(1); setCategory('RETRY') }}><span>Auto retry</span><strong>{summary.retry.toLocaleString()}</strong></button>
      <button className={`active ${category === 'ACTIVE' ? 'selected' : ''}`} onClick={() => { setPage(1); setCategory('ACTIVE') }}><span>Preparing / waiting</span><strong>{summary.active.toLocaleString()}</strong></button>
      <button className={`overdue ${category === 'OVERDUE' ? 'selected' : ''}`} onClick={() => { setPage(1); setCategory('OVERDUE') }}><span>Overdue / waiting production</span><strong>{(summary.overdue || 0).toLocaleString()}</strong></button>
      <button className={`expired ${category === 'EXPIRED' ? 'selected' : ''}`} onClick={() => { setPage(1); setCategory('EXPIRED') }}><span>Expired / never produced</span><strong>{summary.expired.toLocaleString()}</strong></button>
    </div>}
    <div className="planning-detail-filter"><p>{category === 'EXPIRED' ? 'Expired incomplete items remain visible until the 60-day cleanup.' : 'Incomplete schedules stop retrying after 14 days; prepared schedules wait up to 60 days for production.'}</p><label>Show<select value={category} onChange={event => { setPage(1); setCategory(event.target.value) }}><option value="ALL">All unresolved</option><option value="ATTENTION">Needs attention</option><option value="RETRY">Auto retry</option><option value="ACTIVE">Preparing / waiting</option><option value="OVERDUE">Overdue / waiting production</option><option value="EXPIRED">Expired / never produced</option></select></label></div>
    {resource.error ? <div className="database-error">{resource.error}</div> : !data ? <div className="database-loading">Loading planning preparation...</div> : <>
      <div className="jobs-table planning-detail-table"><table><thead><tr><th>PRIORITY / STATUS</th><th>WORK ORDER</th><th>PRODUCTION DATE</th><th>MODEL / LINE</th><th>PROBLEM</th><th>ATTEMPTS</th><th>NEXT ACTION</th><th>{category === 'EXPIRED' ? 'EXPIRED AT' : 'LAST CHECKED'}</th></tr></thead><tbody>{data.items.length === 0 ? <tr><td className="mes-empty" colSpan="8">No preparation items match this filter.</td></tr> : data.items.map(item => { const issue = planningIssue(item); return <tr key={item.id}><td><span className={`planning-state ${item.status.toLowerCase()}`}>{issue.status}</span><small className={`planning-priority ${issue.priority}`}>{issue.priorityLabel}</small></td><td><strong>{item.workOrder}</strong><small>{item.sourceType === 'MACHINE_FALLBACK' ? 'Machine fallback' : 'Planning'}</small></td><td>{formatDateTime(item.productionDate)}</td><td><strong>{item.model}</strong><small>{item.lineCode}</small></td><td className="planning-problem"><strong>{issue.problem}</strong><small>{item.lastError || issue.detail}</small></td><td>{item.attemptCount}</td><td className="planning-action"><strong>{issue.action}</strong><small>{item.nextRetryAt ? `Next retry ${formatDateTime(item.nextRetryAt)}` : issue.actionDetail}</small></td><td>{formatDateTime(item.expiredAt || item.lastSyncedAt)}</td></tr> })}</tbody></table></div>
      <JobsPagination value={data.pagination || emptyPage} setPage={setPage} setPageSize={value => { setPage(1); setPageSize(value) }}/>
    </>}
  </section>
}

function planningIssue(item) {
  const issues = {
    AUTH_REQUIRED: { status: 'Authentication required', priority: 'critical', priorityLabel: 'Action required', problem: 'MES session is unavailable', detail: 'Planning details cannot be loaded without authentication.', action: 'Sign in to MES', actionDetail: 'Then refresh or wait for the worker.' },
    NEEDS_REVIEW: { status: 'Needs review', priority: 'critical', priorityLabel: 'Action required', problem: 'Planning data is incomplete or invalid', detail: 'A required value could not be prepared automatically.', action: 'Review planning data', actionDetail: 'Correct the missing value and refresh.' },
    OVERDUE_WAITING: { status: 'Overdue waiting', priority: 'waiting', priorityLabel: '60-day hold', problem: 'Production date has passed but no result was received', detail: 'Prepared targets remain available during the 60-day waiting period.', action: 'Wait for production', actionDetail: 'It will expire 60 days after the DPS start date if still unused.' },
    RETRY_PENDING: { status: 'Auto retry', priority: 'retry', priorityLabel: 'Automatic', problem: 'Preparation request did not complete', detail: 'The worker will retry automatically.', action: 'No action required', actionDetail: 'Monitor the next retry time.' },
    PREPARING: { status: 'Preparing', priority: 'active', priorityLabel: 'In progress', problem: 'Preparing work-order data', detail: 'The worker is currently processing this WO.', action: 'No action required', actionDetail: 'Wait for preparation to finish.' },
    WAITING_TARGET: { status: 'Waiting for target', priority: 'waiting', priorityLabel: 'Waiting', problem: 'Part target is not ready', detail: 'Target data has not been resolved yet.', action: 'Wait for target data', actionDetail: 'The worker will continue checking.' },
    PARTS_READY: { status: 'Parts ready', priority: 'active', priorityLabel: 'In progress', problem: 'Preparing remaining WO data', detail: 'Part information is ready.', action: 'No action required', actionDetail: 'Preparation will continue automatically.' },
    DISCOVERED: { status: 'Discovered', priority: 'active', priorityLabel: 'Queued', problem: 'Waiting to begin preparation', detail: 'The schedule was discovered by Planning.', action: 'No action required', actionDetail: 'The worker will process this WO.' },
    EXPIRED_UNUSED: { status: 'Expired unused', priority: 'expired', priorityLabel: 'History', problem: 'The planned WO passed its retention period without production', detail: 'Preparation stopped because this planned WO was never produced.', action: 'No retry', actionDetail: 'If production arrives later, it will use Machine Fallback.' },
  }
  return issues[item.status] || { status: item.status.replaceAll('_', ' '), priority: 'waiting', priorityLabel: 'Waiting', problem: 'Preparation is pending', detail: 'Waiting for the worker.', action: 'Monitor', actionDetail: 'Refresh to see the latest state.' }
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

function MesDeliveryQueue({ refresh, onClose }) {
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const { data, error } = useApiResource(options => rotorApi.mesDeliveryQueue({ page, pageSize }, options), [page, pageSize], refresh)
  return <section className="jobs-panel mes-failures-panel jobs-queue-panel">
    <div className="jobs-panel-head">
      <div><h2>MES delivery queue</h2><p>Oldest first &middot; Updates every 30 seconds</p></div>
      <div className="database-actions"><button type="button" onClick={onClose}>Close</button></div>
    </div>
    {error ? <div className="database-error">{error}</div> : !data ?
      <div className="database-loading">Loading MES queue...</div> : <>
        <MesDeliveryTable data={data} pending/>
        <JobsPagination value={data.pagination} setPage={setPage} setPageSize={value => { setPage(1); setPageSize(value) }}/>
      </>}
  </section>
}

function deliveryDetail(item) {
  const detail = item.detail
  if (!detail) return String.fromCharCode(8212)
  const match = detail.match(/MES \/mes\/get-test-data(?: HTTP (\d+))?/)
  if (!match) return detail
  const split = match.index + match[0].length
  return <div className="mes-history-message">
    <strong>{match[1] ? 'MES API error' : 'MES history'} &middot; {match[0].slice(4)}</strong>
    <span>{detail.slice(split).replace(/^: */,'')}</span>
  </div>
}

function MesDeliveryTable({ data, pending = false, hiddenView, onToggle, onFix, disabled }) {
  return <div className="jobs-table mes-failures-table"><table><thead><tr><th>{pending ? 'RECEIVED' : 'UPDATED'}</th><th>WORK ORDER</th><th>SERIAL / PART</th><th>PROCESS</th><th>RESULT</th><th>STATUS</th><th>ATTEMPTS</th><th>DETAIL</th>{!pending && <th>ACTIONS</th>}</tr></thead><tbody>{data.items.length === 0 ? <tr><td className="mes-empty" colSpan={pending ? 8 : 9}>{pending ? 'No pending MES deliveries.' : hiddenView ? 'No hidden failures.' : 'No visible failures.'}</td></tr> : data.items.map(item => <tr key={item.resultId}><td>{formatDateTime(pending ? item.receivedAt : item.updatedAt)}</td><td><strong>{item.workOrder}</strong></td><td><strong>{item.serialNumber}</strong><small>{item.partNo}</small></td><td>{processLabel(item.process)}</td><td>{item.result}</td><td><span className={`mes-failure-state ${item.state.toLowerCase()}`}>{pending ? item.state.replaceAll('_', ' ') : failureStateLabel(item.state)}</span></td><td>{item.attempts}</td><td className="job-detail">{deliveryDetail(item)}</td>
        {!pending && <td>
          {!hiddenView && item.canFixRoute && <button type="button" className="route-fix" disabled={disabled}
            onClick={() => onFix(item)}>Fix Route</button>}
          <button type="button" className="failure-view-action" disabled={disabled}
          onClick={() => onToggle(item)}>{hiddenView ? 'Restore' : 'Hide'}</button></td>}
      </tr>)}</tbody></table></div>
}

function MesDeliveryFailures({ onClose, refresh, onRefresh }) {
  const [repair, setRepair] = useState(null)
  const [hiddenView, setHiddenView] = useState(false)
  async function toggleItem(item) {
    if (checking) return
    setChecking(true)
    setCheckError('')
    setSummary(null)
    try {
      await rotorApi.setMesFailureHidden(item.resultId, item.updatedAt, !hiddenView)
      if (page > 1 && data.items.length === 1) setPage(page - 1)
    } catch (error) {
      setCheckError(error.message)
    } finally {
      onRefresh()
      setChecking(false)
    }
  }
  const [checking, setChecking] = useState(false)
  const [progress, setProgress] = useState('')
  const [summary, setSummary] = useState(null)
  const [checkError, setCheckError] = useState('')
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  useEffect(() => {
    const showVisible = () => {
      setHiddenView(false)
      setPage(1)
    }
    window.addEventListener('rotor:openFailures', showVisible)
    return () => window.removeEventListener('rotor:openFailures', showVisible)
  }, [])
  const resource = useApiResource(options => rotorApi.mesDeliveryFailures({ page, pageSize, hiddenView }, options), [page, pageSize, hiddenView], refresh)
  const data = resource.data
  async function recheckAll() {
    if (checking) return
    setChecking(true)
    setCheckError('')
    setSummary(null)
    try {
      const orders = await rotorApi.mesFailureOrders()
      if (!Array.isArray(orders)) throw new Error('Recheck is unavailable. Check the API version.')
      const totals = { total: 0, confirmed: 0, queued: 0, held: 0, skipped: 0, errors: [], reasons: [] }
      for (const [index, order] of orders.entries()) {
        setProgress(`WO ${order} · ${index + 1} of ${orders.length}`)
        try {
          const result = await rotorApi.recheckMesDeliveries(order)
          if (!result) throw new Error('Recheck endpoint unavailable.')
          for (const key of ['total', 'confirmed', 'queued', 'held', 'skipped']) totals[key] += result[key]
          totals.errors.push(...result.errors)
          if (result.reasons?.length) totals.reasons.push(`WO ${order}: ${result.reasons.join(" | ")}`)
        } catch (error) {
          if ([401, 403].includes(error.status)) throw error
          totals.errors.push(`WO ${order}: ${error.message}. Refresh to check its status.`)
        }
        setSummary({ ...totals, errors: [...totals.errors], reasons: [...totals.reasons] })
      }
      if (!orders.length) setSummary(totals)
    } catch (error) {
      setCheckError(error.message)
    } finally {
      setPage(1)
      onRefresh()
      setChecking(false)
      setProgress('')
    }
  }
  return <section className="jobs-panel mes-failures-panel">
    {repair && <RouteRecovery item={repair} onRefresh={onRefresh} onClose={() => setRepair(null)}/>}
    <div className="jobs-panel-head">
      <div><h2>MES delivery failures</h2><p>Recheck All checks visible failures across all pages. Hidden items are skipped.</p></div>
      <div className="database-actions">
        {!hiddenView && <button disabled={checking || !data?.pagination.totalItems || resource.loading} onClick={recheckAll}>{checking ? 'Checking MES…' : 'Recheck All'}</button>}
        <button disabled={checking} onClick={onRefresh}>Refresh</button>
        <button className="planning-close" disabled={checking} onClick={onClose}>Close</button>
      </div>
    </div>
    <div className="failure-view-tools">
      <button type="button" className="failure-view-action" disabled={checking} onClick={() => {
        setHiddenView(!hiddenView)
        setSummary(null)
        setCheckError('')
        setPage(1)
      }}>{hiddenView ? 'Back to failures' : 'Show hidden'}</button>
      <small>{hiddenView ? 'Hidden failures' : 'Visible failures'} &middot; Hide and Restore apply to everyone.</small>
    </div>
    {progress && <div className="database-loading" role="status">{progress}</div>}
    {checkError && <div className="database-error" role="alert">{checkError}</div>}
    {summary && <div className="database-loading" role="status">
      {summary.total} total · {summary.confirmed} confirmed · {summary.queued} queued · {summary.held} require review · {summary.skipped} skipped
      {summary.errors.map(message => <div className="mes-api-error" key={message}>{message}</div>)}
      {summary.reasons.length > 0 && <details><summary>Review reasons by work order</summary>
        {summary.reasons.map(reason => <div key={reason}>{reason}</div>)}
      </details>}
    </div>}
    {resource.error ? <div className="database-error">{resource.error}</div> : !data ? <div className="database-loading">Loading MES delivery failures...</div> : <>
      <MesDeliveryTable data={data} onFix={setRepair} hiddenView={hiddenView} onToggle={toggleItem} disabled={checking || resource.loading}/>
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
