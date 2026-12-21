import { useVisiblePolling } from '../hooks/useVisiblePolling.js'
import { lazy, Suspense, useEffect, useState } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { Icon } from '../components/Dashboard.jsx'
import { navigate } from '../useRoute.js'
import './SystemJobs.css'
import './SystemJobs.polish.css'
import './SystemJobs.layout.css'

const MesDeliveryQueue = lazy(() => import('./MesDeliveryPanels.jsx').then(m => ({ default: m.MesDeliveryQueue })))
const MesDeliveryFailures = lazy(() => import('./MesDeliveryPanels.jsx').then(m => ({ default: m.MesDeliveryFailures })))
const WorkerHealth = lazy(() => import('./WorkerHealth.jsx'))
const PlanningHistory = lazy(() => import('./PlanningHistory.jsx'))
const MesRouteHistory = lazy(() => import('./MesRouteHistory.jsx'))
const DatabaseMonitor = lazy(() => import('./DatabaseMonitor.jsx'))
const PlanningPreparationDetails = lazy(() => import('./PlanningJobPanels.jsx').then(m => ({ default: m.PlanningPreparationDetails })))
const IncompleteProductionData = lazy(() => import('./PlanningJobPanels.jsx').then(m => ({ default: m.IncompleteProductionData })))

const emptyPage = { page: 1, pageSize: 10, totalItems: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false }

export default function SystemJobs({ canManageSettings }) {
  const [refresh, setRefresh] = useState(0)
  const [jobPage, setJobPage] = useState(1)
  const [jobPageSize, setJobPageSize] = useState(10)
  const [section, setSection] = useState(() => new URLSearchParams(location.search).has('trace') ? 'routes' : 'overview')
  const showPlanning = section === 'history'
  const [planningPage, setPlanningPage] = useState(1)
  const [planningPageSize, setPlanningPageSize] = useState(10)
  const [activePanel, setActivePanel] = useState(() =>
    new URLSearchParams(window.location.search).get('panel') === 'failures' ? 'failures' : null)
  useEffect(() => {
    const open = () => {
      setSection('overview')
      setActivePanel('failures')
      setRefresh(value => value + 1)
      window.scrollTo(0, 0)
    }
    window.addEventListener('rotor:openFailures', open)
    return () => window.removeEventListener('rotor:openFailures', open)
  }, [])
  const togglePanel = panel => setActivePanel(current => current === panel ? null : panel)
  const closePanel = () => setActivePanel(null)
  const skipJobs = section === 'routes' || section === 'database'
  const resource = useApiResource(options => skipJobs ? Promise.resolve(null) : rotorApi.systemJobs({ jobPage, jobPageSize,
    includePlanningRuns: showPlanning, planningPage, planningPageSize }, options),
    [jobPage, jobPageSize, showPlanning, planningPage, planningPageSize, skipJobs], skipJobs ? 0 : refresh)
  useVisiblePolling(setRefresh, section !== 'database')
  const data = resource.data
  const jobs = data?.jobs || []
  const healthy = data?.jobSummary?.healthy ?? jobs.filter(job => ['HEALTHY','RUNNING','WAITING'].includes(job.status)).length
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
  const queue = data?.queues?.find(q => q.queueName === 'MES_DELIVERY')
  const actions = [
    ['failures', 'bell', 'MES delivery failures', mesFailures?.pendingCount, 'Visible failures to review', mesFailures?.pendingCount],
    ['incomplete', 'list', 'Incomplete production data', incompleteProduction?.pendingCount, 'Work orders with missing data', incompleteProduction?.pendingCount],
    ['planning', 'calendar', 'Planning preparation', planningTotal, `${planningActive?.pendingCount ?? 0} preparing · ${planningRetry?.pendingCount ?? 0} retrying · ${planningAttention?.pendingCount ?? 0} need attention`, planningAttention?.pendingCount],
    ['queue', 'link', 'MES delivery queue', queue?.pendingCount, queue?.oldestAt ? 'Oldest received ' + formatDateTime(queue.oldestAt) : 'Waiting for delivery'],
  ]
  const sections = [['overview','Overview'], ['workers','Workers'], ['history','Planning history'], ['routes','MES Route History'], ['database','Database']]
  return <div className="jobs-page">
    <section className="jobs-head">
      <div><span>SYSTEM / OPERATIONS</span><h1>System Jobs</h1>
        {!skipJobs && <p>{data ? (resource.error ? 'Last known data' : 'Updated') + ' · ' + formatDateTime(data.generatedAt) : 'Loading system status...'} · Refreshes every 30 seconds</p>}
      </div>
      <div className="jobs-head-actions">
        {canManageSettings && <button type="button" onClick={() => navigate('/system-jobs/machine-settings')}><Icon name="settings" size={17}/>Settings</button>}
        {section !== 'database' && <button type="button" onClick={() => setRefresh(value => value + 1)}><Icon name="refresh" size={17}/>Refresh</button>}
      </div>
    </section>
    {resource.error && <div className="jobs-error">{resource.error}<button onClick={resource.reload}>Retry</button></div>}
    <nav className="sj-nav" aria-label="System jobs">
      {sections.map(([key,label]) => <button key={key} aria-current={section === key ? 'page' : undefined}
        onClick={() => { if (key === 'overview' && location.search.includes('trace=')) navigate('/system-jobs'); else setSection(key); closePanel() }}>{label}
        {key === 'workers' && attention > 0 && <b>{attention}</b>}</button>)}
    </nav>
    <Suspense fallback={<p role="status">Loading panel...</p>}>
    {section === 'routes' && <MesRouteHistory refresh={refresh}/>}
    {section === 'overview' && <>
      <div className="sj-summary">
        <section className="jobs-panel">
          <div className="jobs-panel-head"><h2>Queues &amp; issues</h2></div>
          <div className="sj-actions">{actions.map(([key,icon,label,count,hint,warn]) =>
            <button type="button" key={key} aria-expanded={activePanel === key}
              className={warn ? 'sj-warning' : ''} onClick={() => togglePanel(key)}>
              <i><Icon name={icon} size={18}/></i><span>{label}<small>{hint}</small></span>
              <strong>{data ? (count ?? 0).toLocaleString() : '—'}</strong><Icon name="chev" size={15}/>
            </button>)}</div>
        </section>
        <section className="jobs-panel">
          <div className="jobs-panel-head"><h2>System health</h2></div>
          <button className="sj-workers" type="button" onClick={() => setSection('workers')}>
            <span>Healthy workers<strong>{data ? healthy + ' / ' + totalJobs : '—'}</strong></span>
            <span className={attention ? 'sj-warning' : ''}>{data ? attention ? attention + ' need attention' : 'View workers' : 'Loading...'} <Icon name="chev" size={15}/></span>
          </button>
          {data?.mes && <MesHealth mes={data.mes} generatedAt={data.generatedAt} stale={!!resource.error} summary/>}
        </section>
      </div>
    {activePanel === 'queue' && <MesDeliveryQueue canClear={canManageSettings} onRefresh={() => setRefresh(value => value + 1)} refresh={refresh} onClose={closePanel}/>}
    {activePanel === 'failures' && <MesDeliveryFailures refresh={refresh} onRefresh={() => setRefresh(value => value + 1)} onClose={closePanel}/>}
    {activePanel === 'incomplete' && <IncompleteProductionData onClose={closePanel}/>}
    {activePanel === 'planning' && <PlanningPreparationDetails onClose={closePanel}/>}
      {!activePanel && data?.mes && <MesHealth mes={data.mes} generatedAt={data.generatedAt} stale={!!resource.error}/>}
    </>}
    {section === 'workers' && <WorkerHealth {...{ jobs, healthy, attention, jobsPage, setJobPage, setJobPageSize }}/>}
    {showPlanning && <PlanningHistory {...{ data, setSection, planning, setPlanningPage, setPlanningPageSize }}/>}
    {section === 'database' && <DatabaseMonitor onClose={() => setSection('overview')}/>}
    </Suspense>
  </div>
}

function MesHealth({ mes, generatedAt, stale, summary = false }) {
  const { network, diskUsed, worker, counts } = mes
  const overdue = counts.oldestDue ? Math.max(0, Math.floor((Date.parse(generatedAt) - Date.parse(counts.oldestDue)) / 60000)) : 0
  const connection = network.lastAt && network.state === 'CONNECTED' && Date.parse(generatedAt) - Date.parse(network.lastAt) > 300000
    ? 'IDLE' : network.state
  const readings = [
    ['MES connection', connection, !['CONNECTED', 'IDLE'].includes(connection)],
    ['Delivery worker', worker, !['HEALTHY', 'RUNNING'].includes(worker)],
    ['Database', stale ? 'Unknown' : 'Connected', stale],
    ['Server disk usage', diskUsed == null ? 'Unavailable' : diskUsed + '%', diskUsed >= 85],
    ['Incoming / min', (counts.incoming / 5).toFixed(1)],
    ['Sent / min', (counts.sent / 5).toFixed(1)],
    ['Last MES response', network.lastMs == null ? 'No sample' : network.lastMs + ' ms'],
    ['Oldest overdue', counts.oldestDue ? (overdue ? overdue + ' min' : '< 1 min') : 'None', overdue >= 10],
    ['Waiting for yield', counts.waitingYield],
    ['Unverified', counts.unverified, counts.unverified > 0],
    ['Line locked', counts.lineLocked],
    ['Waiting for MES unlock', counts.waitingUnlock || 0],
    ['Not open', counts.notOpen],
    ['Paused', counts.paused ?? 0],
  ]
  const group = (title, items) => <section className="sj-metrics" key={title}>
    {title && <h3>{title}</h3>}
    <dl>{items.map(([label, value, alert]) => <div key={label} className={alert ? 'sj-warning' : ''}>
      <dt>{label}</dt><dd>{value}</dd>
    </div>)}</dl>
  </section>
  if (summary) return group('',readings.slice(0,4))
  return <section className="jobs-panel sj-mes">
    <div className="jobs-panel-head"><div><h2>MES delivery health</h2>
      <p>Rates are averages over the last 5 minutes. Paused orders are excluded from overdue time.</p>
    </div></div>
    <div className="sj-groups">
      {group('Throughput', readings.slice(4,8))}
      {group('Verification', readings.slice(8,10))}
      {group('Work orders on hold', readings.slice(10))}
    </div>
    <p className="sj-foot">Last MES call on this instance · {network.lastAt ? formatDateTime(network.lastAt) : 'No calls yet'}
      {network.failures > 0 && ' · Consecutive failures ' + network.failures}</p>
  </section>
}
