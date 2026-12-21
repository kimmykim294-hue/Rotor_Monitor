import WorkOrderLink from '../components/WorkOrderLink.jsx'
import { useState } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import JobsPagination from './JobsPagination.jsx'
const emptyPage = { page: 1, pageSize: 10, totalItems: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false }

export function PlanningPreparationDetails({ onClose }) {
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
      <div className="jobs-table planning-detail-table"><table><thead><tr><th>PRIORITY / STATUS</th><th>WORK ORDER</th><th>PRODUCTION DATE</th><th>MODEL / LINE</th><th>PROBLEM</th><th>ATTEMPTS</th><th>NEXT ACTION</th><th>{category === 'EXPIRED' ? 'EXPIRED AT' : 'LAST CHECKED'}</th></tr></thead><tbody>{data.items.length === 0 ? <tr><td className="mes-empty" colSpan="8">No preparation items match this filter.</td></tr> : data.items.map(item => { const issue = planningIssue(item); return <tr key={item.id}><td><span className={`planning-state ${item.status.toLowerCase()}`}>{issue.status}</span><small className={`planning-priority ${issue.priority}`}>{issue.priorityLabel}</small></td><td><strong><WorkOrderLink value={item.workOrder}/></strong><small>{item.sourceType === 'MACHINE_FALLBACK' ? 'Machine fallback' : 'Planning'}</small></td><td>{formatDateTime(item.productionDate)}</td><td><strong>{item.model}</strong><small>{item.lineCode}</small></td><td className="planning-problem"><strong>{issue.problem}</strong><small>{item.lastError || issue.detail}</small></td><td>{item.attemptCount}</td><td className="planning-action"><strong>{issue.action}</strong><small>{item.nextRetryAt ? `Next retry ${formatDateTime(item.nextRetryAt)}` : issue.actionDetail}</small></td><td>{formatDateTime(item.expiredAt || item.lastSyncedAt)}</td></tr> })}</tbody></table></div>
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

export function IncompleteProductionData({ onClose }) {
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [refresh, setRefresh] = useState(0)
  const resource = useApiResource(options => rotorApi.incompleteProductionData({ page, pageSize }, options), [page, pageSize], refresh)
  const data = resource.data
  return <section className="jobs-panel incomplete-production-panel">
    <div className="jobs-panel-head"><div><h2>Production data incomplete</h2><p>Only work orders with production already received and incomplete part or target data.</p></div><div className="database-actions"><button onClick={() => setRefresh(value => value + 1)}>Refresh</button><button className="planning-close" onClick={onClose}>Close</button></div></div>
    {resource.error ? <div className="database-error">{resource.error}</div> : !data ? <div className="database-loading">Loading incomplete work orders...</div> : <>
      <div className="jobs-table incomplete-production-table"><table><thead><tr><th>FIRST RECEIVED</th><th>WORK ORDER</th><th>MODEL</th><th>KNOWN PARTS</th><th>MISSING DATA</th><th>LAST ERROR</th></tr></thead><tbody>{data.items.length === 0 ? <tr><td className="mes-empty" colSpan="6">All produced work orders have complete part and target data.</td></tr> : data.items.map(item => <tr key={item.workOrderId}><td>{formatDateTime(item.firstResultAt)}</td><td><strong><WorkOrderLink value={item.workOrder}/></strong></td><td>{item.model}</td><td>{item.partNumbers || '—'}</td><td><div className="missing-data-list">{item.missingPartNo && <span>Part No</span>}{item.missingPartName && <span>Part Name</span>}{item.missingWoTarget && <span>WO Target</span>}{item.missingPartTarget && <span>Part Target</span>}</div></td><td className="job-detail">{item.lastError || 'Waiting for preparation'}</td></tr>)}</tbody></table></div>
      <JobsPagination value={data.pagination || emptyPage} setPage={setPage} setPageSize={value => { setPage(1); setPageSize(value) }}/>
    </>}
  </section>
}

