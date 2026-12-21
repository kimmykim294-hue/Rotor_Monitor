import WorkOrderLink from '../components/WorkOrderLink.jsx'
import { usePageState } from '../hooks/usePageState.js'
import { useState } from 'react'
import { Icon, PageTitle } from '../components/Dashboard.jsx'
import { formatDateTime, formatOpCycleTime, rotorApi, toMachineCard } from '../api/rotorApi.js'
import { useMachineDirectory } from '../hooks/useMachineDirectory.js'
import { ExtensionSummary } from '../components/ProductionExtensions.jsx'
import { WorkOrderGroups } from '../components/WorkOrderGroups.jsx'
import { effectiveMachineStatus, summarizeAlarmReason } from '../utils/machineStatus.js'
import { utcPeriod } from '../utils/productionPeriod.js'

const PAGE_SIZE = 10
const MACHINE_PAGE_SIZES = [9, 12, 24, 48, 100]
const statuses = ['Online', 'Offline', 'Idle', 'Maintenance', 'CALCULATE', 'Alarm', 'Moved']

export default function Machines({ system, systemKey, machineStates = {}, statusNow, changes, openMachine }) {
  const [machineMenu, setMachineMenu] = useState(null)
  const [deleteError, setDeleteError] = useState('')
  const [deleteNotice, setDeleteNotice] = useState('')
  const [deleteRevision, setDeleteRevision] = useState(0)
  const [deleting, setDeleting] = useState(false)

  const openMachineMenu = (event, machine) => {
    if (machine.status !== 'Offline' || deleting) return
    event.preventDefault()
    const bounds = event.currentTarget.getBoundingClientRect()
    setMachineMenu({
      machine,
      x: Math.max(4, Math.min(event.clientX || bounds.left, window.innerWidth - 184)),
      y: Math.max(4, Math.min(event.clientY || bounds.top, window.innerHeight - 52)),
    })
  }

  const deleteOfflineMachine = async machine => {
    setMachineMenu(null)
    if (!window.confirm(`Permanently delete ${machine.name || machine.id} (${machine.id})?`)) return
    setDeleteError('')
    setDeleteNotice('')
    setDeleting(true)
    try {
      await rotorApi.deleteMachine(machine.id)
      setDeleteNotice(`Deleted ${machine.name || machine.id} (${machine.id}).`)
      setPage(1)
      setDeleteRevision(value => value + 1)
    } catch (error) {
      setDeleteError(error.status === 403 ? 'You do not have permission to delete machines.' : error.message)
    } finally {
      setDeleting(false)
    }
  }
  const [filter, setFilter] = usePageState('filter', 'All', 'status', value => ['All', ...statuses].includes(value))
  const [view, setView] = usePageState('view', 'machines', 'view', value => ['machines', 'work-orders'].includes(value))
  const [query, setQuery] = usePageState('query', new URLSearchParams(window.location.search).get('search') || '')
  const [search, setSearch] = usePageState('search', '', 'search')
  const [page, setPage] = usePageState('page', 1, 'page', value => Number.isInteger(value) && value >= 1 && value <= 100000)
  const [machinePageSize, setMachinePageSize] = usePageState('pageSize', 9, 'pageSize', value => MACHINE_PAGE_SIZES.includes(value))
  const submitSearch = event => {
    event.preventDefault()
    setSearch(query.trim())
    setPage(1)
  }

  const directory = useMachineDirectory(
    options => view === 'machines'
      ? rotorApi.machines({ page, pageSize: machinePageSize, search, status: filter === 'All' ? null : filter.toUpperCase(), processType: system.processType, summary:true, includeOpCycleTime: true, ...utcPeriod(1) }, options)
      : rotorApi.dashboardWorkOrders({ page, pageSize: PAGE_SIZE, search, processType: system.processType }, options),
    [systemKey, view, page, machinePageSize, search, filter],
    deleteRevision,
    changes,
    view === 'machines',
  )
  const resource = view === 'machines' ? directory : { data: null }
  const workOrderResource = view === 'work-orders' ? directory : { data: null }

  const response = resource.data
  const machines = (response?.items || []).map(item => {
        const machine = toMachineCard(item)
        const event = machineStates[machine.id]
        const state = event && Date.parse(event.lastHeartbeatAt) >= Date.parse(item.lastHeartbeatAt || 0) ? event : null
        const moved = (state?.processType || machine.currentProcessType) !== system.processType
        const status = moved ? 'Moved' : state
          ? effectiveMachineStatus(state.status, state.lastHeartbeatAt, statusNow)
          : effectiveMachineStatus(machine.rawStatus, item.lastHeartbeatAt, statusNow)
        return { ...machine, machineVersion: state?.machineVersion || machine.machineVersion, currentProcessType: state?.processType || machine.currentProcessType, status, rawStatus: status, statusMessage: ['Alarm', 'Maintenance', 'CALCULATE'].includes(status) ? (state ? state.message : machine.statusMessage) : null }
      })
  const counts = response?.counts || { all: 0, online: 0, offline: 0, idle: 0, maintenance: 0, calculate: 0, alarm: 0 }
  const countFor = status => status === 'All' ? counts.all : counts[status.toLowerCase()]
  const selectFilter = status => {
    setFilter(status)
    setPage(1)
  }
  const selectView = nextView => {
    setView(nextView)
    setQuery('')
    setSearch('')
    setFilter('All')
    setPage(1)
  }
  const activeResource = view === 'machines' ? resource : workOrderResource
  const activeResponse = activeResource.data

  return <>
    {deleteError && <div className="data-pending api-error" role="alert">{deleteError}</div>}
    {(deleting || deleteNotice) && <div className="data-pending" role="status">{deleting ? 'Deleting machine…' : deleteNotice}</div>}
    {machineMenu && <div className="machine-menu-overlay" onClick={() => setMachineMenu(null)}>
      <button type="button" className="machine-delete-menu" autoFocus
        style={{ left: machineMenu.x, top: machineMenu.y }}
        onKeyDown={event => { if (event.key === 'Escape') setMachineMenu(null) }}
        onClick={event => { event.stopPropagation(); void deleteOfflineMachine(machineMenu.machine) }}>
        Delete machine
      </button>
    </div>}
    <PageTitle system={system} title="Machines" sub="Live status and production overview for every registered machine" showActions={false}/>
    {activeResource.error && <div className="data-pending api-error"><Icon name="bell"/><div><strong>Unable to load data</strong><span>{activeResource.error}</span></div></div>}
    <section className="floor-machines compact-fleet machines-directory" aria-busy={activeResource.loading}>
      <div className="directory-tabs" role="tablist">
        <button role="tab" aria-selected={view === 'machines'} className={view === 'machines' ? 'selected' : ''} onClick={() => selectView('machines')}><Icon name="machine" size={17}/><span>Machines<small>View every registered machine</small></span></button>
        <button role="tab" aria-selected={view === 'work-orders'} className={view === 'work-orders' ? 'selected' : ''} onClick={() => selectView('work-orders')}><Icon name="list" size={17}/><span>Work Orders<small>Group machines by active WO</small></span></button>
      </div>
      <div className="floor-section-heading">
        <div><h2>{view === 'machines' ? 'Machine Details' : 'Active Work Orders'}</h2><p>{view === 'machines' ? 'All registered machines with their latest state and production values.' : 'Machines currently assigned to each running work order.'}</p></div>
        <div className="fleet-tools">
          <form className="fleet-search-form" onSubmit={submitSearch}>
            <label className="fleet-search"><Icon name="search" size={17}/><input aria-label={view === 'machines' ? 'Search machines by ID, name, model or location' : 'Search work orders'} value={query} onChange={event => setQuery(event.target.value)} placeholder={view === 'machines' ? 'Search name, ID, model, location...' : 'Search WO, model, machine...'}/></label>
            <button className="fleet-search-button" type="submit" disabled={activeResource.loading}>Search</button>
          </form>
        </div>
      </div>
      {view === 'machines' && <div className="floor-filters directory-status-filters" aria-label="Filter machine status">
            {['All', ...statuses].map(status => <button key={status} aria-pressed={filter === status} className={filter === status ? 'selected' : ''} onClick={() => selectFilter(status)}>{status} <b>{countFor(status) || 0}</b></button>)}
      </div>}
      <div className="fleet-result"><span>Showing <strong>{view === 'machines' ? machines.length : (activeResponse?.items?.length || 0)}</strong> of {activeResponse?.total || 0} {view === 'machines' ? 'machines' : 'work orders'}</span><span><i/> Live status updates</span></div>
      {activeResource.loading && !(activeResponse?.items?.length) && <div className="fleet-empty"><Icon name="clock"/><strong>Loading {view === 'machines' ? 'machines' : 'work orders'}...</strong></div>}
      {view === 'machines' && <div className="compact-machine-grid">
        {machines.map(machine => {
          const job = machine.status === 'Moved' ? null : machine.currentJob
          const progress = job?.targetQty > 0 && job.actualQty != null
            ? Math.min(100, job.actualQty / job.targetQty * 100) : null
          return <article role="button" tabIndex={0} onContextMenu={event => openMachineMenu(event, machine)} onKeyDown={event => { if (event.target === event.currentTarget && (event.key === 'Enter' || event.key === ' ')) { event.preventDefault(); openMachine(machine.id) } }} className={`compact-machine ${machine.status.toLowerCase()}`} key={machine.id} onClick={() => openMachine(machine.id)}>
            {machine.status === 'Moved' && <small>Current process: {machine.currentProcessType === 'ACTIVE_BALANCE' ? 'Balance' : 'Insert'}</small>}
            <div className="compact-head"><span className="machine-symbol"><i/></span><span className="compact-name"><span className="compact-title-line"><b>{machine.name}</b>{machine.location?.trim() && <span className="compact-location" title={machine.location}><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true"><path d="M20 10c0 6-8 12-8 12S4 16 4 10a8 8 0 1 1 16 0Z"/><circle cx="12" cy="10" r="3"/></svg><span>{machine.location}</span></span>}</span><small><span>{machine.deviceName?.trim() || machine.id}</span>{machine.machineVersion?.trim() && <em title={`Machine version ${machine.machineVersion}`}>v{machine.machineVersion}</em>}</small></span><span className="compact-status"><i/>{machine.status}</span></div>
            <div className="compact-values"><span><small>Avg. OP Cycle Time · Current WO</small><strong>{formatOpCycleTime(machine.averageOpCycleTimeSeconds)}</strong></span><span><small>Output today</small><strong>{machine.output.toLocaleString()} <em>pcs</em></strong></span></div>
            {['Alarm', 'Maintenance', 'CALCULATE'].includes(machine.status) && machine.statusMessage && <div className={`machine-error-message ${machine.status === 'Maintenance' ? 'maintenance-message' : machine.status === 'CALCULATE' ? 'calculate-message' : ''}`} title={machine.statusMessage}><Icon name="bell" size={13}/><span>{summarizeAlarmReason(machine.statusMessage)}</span></div>}
            <div className="machine-card-job">
              {job ? <><div className="machine-job-product"><span><small>Work Order</small>{job.workOrder && <b><WorkOrderLink value={job.workOrder}/></b>}</span><span><small>Model</small><b title={job.model || undefined}>{job.model || '—'}</b></span><span><small>Rotor No</small><b title={job.partNo || undefined}>{job.partNo || '—'}</b></span><span><small>Rotor Name</small><b title={job.partName || undefined}>{job.partName || '—'}</b></span></div>
                <small>Part PASS / Part target</small>
                <strong>{job.actualQty?.toLocaleString() ?? '—'} / {job.targetQty?.toLocaleString() ?? '—'} <small>pcs</small></strong>
                {progress == null ? <small>{job.partNo ? (job.targetError ?? (job.targetQty === 0 ? 'Part target is 0' : 'No valid planQty for this Part No in WO detail')) : 'Waiting for Part No'}</small>
                  : <div className="compact-load"><span><i style={{ width: `${progress}%` }}/></span><small>{progress.toFixed(1)}%</small></div>}
              </> : <span>Current WO <b>No active WO</b></span>}
            </div>
          </article>
        })}
      </div>}
      {view === 'work-orders' && <div className="work-order-groups">
        {(Array.isArray(activeResponse?.items) ? activeResponse.items : []).filter(Boolean).map(group => {
          const historyMachineCount = new Set((group.groups || []).flatMap(item => (item.machines || []).map(machine => machine.machineId))).size
          const actual = group.actualQty == null ? null : Number(group.actualQty)
          const target = Number(group.targetQty || 0)
          const percent = target > 0 && actual != null ? 100 * actual / target : null
          return <article className="work-order-group" key={group.workOrder}>
            <header>
              <div>
                <small>WORK ORDER</small>
                <h3><WorkOrderLink value={group.workOrder}/></h3>
                <p>{group.model || 'Model not available'}</p>
              </div>
              <div className="wo-machine-total">
                <strong><Icon name="machine" size={19}/>{historyMachineCount}</strong>
                <span>{historyMachineCount === 1 ? 'machine' : 'machines'} with history</span>
              </div>
            </header>
            {group.mesLock && <div className="wo-mes-lock">
              <strong>{group.mesLock.holdState?.replaceAll('_', ' ') || 'Waiting for MES unlock'}</strong>
              <span>Next retry {formatDateTime(group.mesLock.nextRetryAt)}</span>
              <span>MES sent <b>{group.mesLock.sent.toLocaleString()}</b> &middot; Outstanding <b>{group.mesLock.outstanding.toLocaleString()}</b></span>
              <details><summary>Lock details</summary>
                <p>{group.mesLock.lastResponse}</p>
                <p>Locked {formatDateTime(group.mesLock.lockedAt)} &middot; Last attempt {formatDateTime(group.mesLock.lastAttemptAt)} &middot; Lock responses {group.mesLock.retryCount}</p>
              </details>
            </div>}
            <div className="wo-progress">
              <div className="wo-progress-values">
                <span>Local PASS <strong>{actual?.toLocaleString() ?? '\u2014'}</strong></span>
                <span>/ {target.toLocaleString()} pcs target</span>
                <b>{percent == null ? '\u2014' : percent.toLocaleString('en-US', { maximumFractionDigits: 2 }) + '%'}</b>
              </div>
              <div className="wo-progress-track" aria-hidden="true">
                <div style={{ width: Math.min(100, percent ?? 0) + '%' }}/>
              </div>
            </div>
            {group.extensions?.map(part => <ExtensionSummary key={part.partNo} part={part}/>)}
            <WorkOrderGroups processType={system.processType} workOrder={group} machineStates={machineStates} statusNow={statusNow} openMachine={openMachine}/>
        </article>})}
      </div>}
      {!(activeResponse?.items?.length) && !activeResource.loading && <div className="fleet-empty"><Icon name="search"/><strong>No {view === 'machines' ? 'machines' : 'active work orders'} found</strong><span>Try another search{view === 'machines' ? ' or status filter' : ''}.</span></div>}
      {activeResponse && ((view === 'machines') || (activeResponse.totalPages || 1) > 1) && <div className="history-pagination machine-pagination">
        {view === 'machines' && <label className="machine-page-size">Machines per page
          <select value={machinePageSize} disabled={activeResource.loading} onChange={event => {
            const size = Number(event.target.value)
            if (!MACHINE_PAGE_SIZES.includes(size)) return
            setMachinePageSize(size)
            setPage(1)
          }}>{MACHINE_PAGE_SIZES.map(size => <option key={size} value={size}>{size}</option>)}</select>
        </label>}
        <span>Page <b>{activeResponse.page}</b> of <b>{activeResponse.totalPages}</b> · {activeResponse.total} {view === 'machines' ? 'machines' : 'work orders'}</span>
        <button disabled={activeResource.loading || activeResponse.page <= 1} onClick={() => setPage(value => value - 1)}>Previous</button>
        <button disabled={activeResource.loading || activeResponse.page >= activeResponse.totalPages} onClick={() => setPage(value => value + 1)}>Next</button>
      </div>}
    </section>
  </>
}
