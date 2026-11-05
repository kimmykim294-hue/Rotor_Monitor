import { useEffect, useState } from 'react'
import { Icon, PageTitle } from '../components/Dashboard.jsx'
import { systems } from '../data/dashboardData.js'
import { rotorApi, toMachineCard, toUiStatus } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { effectiveMachineStatus, summarizeAlarmReason } from '../utils/machineStatus.js'
import { utcPeriod } from '../utils/productionPeriod.js'

const PAGE_SIZE = 10
const MACHINE_PAGE_SIZES = [9, 12, 24, 48, 100]
const statuses = ['Online', 'Offline', 'Idle', 'Maintenance', 'CALCULATE', 'Alarm']

export default function Machines({ system, systemKey, machineStates = {}, statusNow, openMachine }) {
  const [filter, setFilter] = useState('All')
  const [view, setView] = useState('machines')
  const [query, setQuery] = useState('')
  const [search, setSearch] = useState('')
  const [page, setPage] = useState(1)
  const [machinePageSize, setMachinePageSize] = useState(9)
  const [refreshRevision, setRefreshRevision] = useState(0)

  useEffect(() => {
    const refreshWhenVisible = () => { if (document.visibilityState === 'visible') setRefreshRevision(value => value + 1) }
    const timer = window.setInterval(refreshWhenVisible, 30000)
    document.addEventListener('visibilitychange', refreshWhenVisible)
    return () => { window.clearInterval(timer); document.removeEventListener('visibilitychange', refreshWhenVisible) }
  }, [systemKey])

  const submitSearch = event => {
    event.preventDefault()
    setSearch(query.trim())
    setPage(1)
  }

  const resource = useApiResource(
    () => view === 'machines'
      ? rotorApi.machines({ page, pageSize: machinePageSize, search, status: filter === 'All' ? null : filter, processType: system.processType, ...utcPeriod(1) })
      : Promise.resolve(null),
    [systemKey, view, page, machinePageSize, search, filter, refreshRevision],
  )
  const workOrderResource = useApiResource(
    () => view === 'work-orders'
      ? rotorApi.dashboardWorkOrders({ page, pageSize: PAGE_SIZE, search, processType: system.processType })
      : Promise.resolve(null),
    [systemKey, view, page, search, refreshRevision],
  )

  const response = resource.data
  const machines = (response?.items || []).map(item => {
        const machine = toMachineCard(item)
        const state = machineStates[machine.id]
        const status = state
          ? effectiveMachineStatus(state.status, state.lastHeartbeatAt, statusNow)
          : effectiveMachineStatus(machine.rawStatus, item.lastHeartbeatAt, statusNow)
        return { ...machine, status, rawStatus: status, statusMessage: ['Alarm', 'Maintenance', 'CALCULATE'].includes(status) ? (state ? state.message : machine.statusMessage) : null }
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
            <label className="fleet-search"><Icon name="search" size={17}/><input value={query} onChange={event => setQuery(event.target.value)} placeholder={view === 'machines' ? 'Search M/C ID, name, model...' : 'Search WO, model, machine...'}/></label>
            <button className="fleet-search-button" type="submit" disabled={activeResource.loading}>Search</button>
          </form>
          {view === 'machines' && <div className="floor-filters" aria-label="Filter machine status">
            {['All', ...statuses].map(status => <button key={status} aria-pressed={filter === status} className={filter === status ? 'selected' : ''} onClick={() => selectFilter(status)}>{status} <b>{countFor(status) || 0}</b></button>)}
          </div>}
        </div>
      </div>
      <div className="fleet-result"><span>Showing <strong>{view === 'machines' ? machines.length : (activeResponse?.items?.length || 0)}</strong> of {activeResponse?.total || 0} {view === 'machines' ? 'machines' : 'work orders'}</span><span><i/> Live status updates</span></div>
      {activeResource.loading && !(activeResponse?.items?.length) && <div className="fleet-empty"><Icon name="clock"/><strong>Loading {view === 'machines' ? 'machines' : 'work orders'}...</strong></div>}
      {view === 'machines' && <div className="compact-machine-grid">
        {machines.map(machine => {
          const target = system === systems.balance ? 5000 : 40
          const load = Math.min(100, Math.round(machine.speed / target * 100))
          return <button className={`compact-machine ${machine.status.toLowerCase()}`} key={machine.id} onClick={() => openMachine(machine.id)}>
            <div className="compact-head"><span className="machine-symbol"><i/></span><span className="compact-name"><span className="compact-title-line"><b>{machine.name}</b>{machine.location?.trim() && <span className="compact-location" title={machine.location}><svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true"><path d="M20 10c0 6-8 12-8 12S4 16 4 10a8 8 0 1 1 16 0Z"/><circle cx="12" cy="10" r="3"/></svg><span>{machine.location}</span></span>}</span><small>{machine.id}</small></span><span className="compact-status"><i/>{machine.status}</span><Icon name="chev" size={15}/></div>
            <div className="compact-values"><span><small>{systemKey === 'balance' ? 'Avg. cycle time' : 'Speed'}</small><strong>{systemKey === 'balance' ? (machine.averageCycleTimeSeconds == null ? '—' : Number(machine.averageCycleTimeSeconds).toLocaleString(undefined, { minimumFractionDigits: 1, maximumFractionDigits: 1 })) : machine.speed.toLocaleString()} <em>{systemKey === 'balance' ? 'sec' : 'pcs/min'}</em></strong></span><span><small>Output</small><strong>{machine.output.toLocaleString()} <em>pcs</em></strong></span></div>
            {['Alarm', 'Maintenance', 'CALCULATE'].includes(machine.status) && machine.statusMessage && <div className={`machine-error-message ${machine.status === 'Maintenance' ? 'maintenance-message' : machine.status === 'CALCULATE' ? 'calculate-message' : ''}`} title={machine.statusMessage}><Icon name="bell" size={13}/><span>{summarizeAlarmReason(machine.statusMessage)}</span></div>}
            {systemKey === 'balance' && <div className="calibration-count" title="Total requests since tracking started; repeated heartbeats count once"><span>Calibration requests</span><strong>{Number(machine.calibrationRequestCount || 0).toLocaleString()}</strong></div>}
            <div className="compact-load"><span><i style={{ width: `${load}%` }}/></span><small>{load}% load</small></div>
            <div className="compact-foot"><span>{machine.model}</span><span>{systemKey === 'balance' ? 'Today' : 'Current period'}</span></div>
          </button>
        })}
      </div>}
      {view === 'work-orders' && <div className="work-order-groups">
        {(activeResponse?.items || []).map(group => {
          const liveMachines = group.machines.map(machine => {
            const state = machineStates[machine.machineId]
            const status = state
              ? effectiveMachineStatus(state.status, state.lastHeartbeatAt, statusNow)
              : effectiveMachineStatus(machine.status, machine.lastHeartbeatAt, statusNow)
            return { ...machine, status, message: ['Alarm', 'Maintenance', 'CALCULATE'].includes(status) ? (state ? state.message : machine.message) : null }
          })
          const onlineCount = liveMachines.filter(machine => toUiStatus(machine.status) === 'Online').length
          const offlineCount = liveMachines.filter(machine => toUiStatus(machine.status) === 'Offline').length
          const idleCount = liveMachines.filter(machine => toUiStatus(machine.status) === 'Idle').length
          const maintenanceCount = liveMachines.filter(machine => toUiStatus(machine.status) === 'Maintenance').length
          const calculateCount = liveMachines.filter(machine => toUiStatus(machine.status) === 'CALCULATE').length
          const alarmCount = liveMachines.filter(machine => toUiStatus(machine.status) === 'Alarm').length
          return <article className="work-order-group" key={group.workOrder}>
          <header><div><small>WORK ORDER</small><h3>{group.workOrder}</h3><p>{group.model || 'Model not available'}</p></div><div className="wo-machine-total"><strong>{group.machineCount}</strong><span>machines</span></div></header>
          <div className="wo-status-summary"><span className="online"><i/>{onlineCount} Online</span><span className="offline"><i/>{offlineCount} Offline</span><span className="idle"><i/>{idleCount} Idle</span><span className="maintenance"><i/>{maintenanceCount} Maintenance</span><span className="calculate"><i/>{calculateCount} CALCULATE</span><span className="alarm"><i/>{alarmCount} Alarm</span><em>{group.actualQty.toLocaleString()} / {group.targetQty.toLocaleString()} pcs</em></div>
          <div className="wo-status-summary"><small>{group.quantitySource === 'MES'
            ? `MES · Last synced ${group.mesSyncedAt ? new Date(group.mesSyncedAt).toLocaleString() : 'unknown'}`
            : 'MES sync pending · Displaying local count'}{group.mesSyncFailed ? ' · Last sync failed' : ''}</small></div>
          <div className="wo-machine-list">{liveMachines.map(machine => <button key={machine.machineId} onClick={() => openMachine(machine.machineId)}><span className={`wo-machine-state ${machine.status.toLowerCase()}`}><i/></span><span><b>{machine.machineName}</b><small>{machine.machineId}{['Alarm', 'Maintenance', 'CALCULATE'].includes(machine.status) && machine.message ? ` · ${summarizeAlarmReason(machine.message)}` : ''}</small></span><em className={machine.status.toLowerCase()}>{machine.status}</em><Icon name="chev" size={15}/></button>)}</div>
        </article>})}
      </div>}
      {!(activeResponse?.items?.length) && !activeResource.loading && <div className="fleet-empty"><Icon name="search"/><strong>No {view === 'machines' ? 'machines' : 'active work orders'} found</strong><span>Try another search{view === 'machines' ? ' or status filter' : ''}.</span></div>}
      {activeResponse && ((view === 'machines' && systemKey === 'balance') || (activeResponse.totalPages || 1) > 1) && <div className="history-pagination machine-pagination">
        {view === 'machines' && systemKey === 'balance' && <label className="machine-page-size">Machines per page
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
