import { useEffect, useState } from 'react'
import { rotorApi, formatDateTime } from '../api/rotorApi.js'
import { Icon } from '../components/Dashboard.jsx'
import { systems } from '../data/dashboardData.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import MesArchivePanel from '../components/MesArchivePanel.jsx'
import './WorkOrderYield.css'

const processes = [
  { type: systems.balance.processType, title: 'Balance' },
  { type: systems.magnet.processType, title: 'Insert' },
]
const quantity = new Intl.NumberFormat()
const percent = new Intl.NumberFormat(undefined, { maximumFractionDigits: 2 })
const formatQty = count => count == null ? '—' : quantity.format(count)
const mesGroupFeedback = group => {
  if (!group.mesSyncError) return null
  const mismatch = group.mesSyncError.includes('MES has no unambiguous quantity for this WO and group')
  return {
    mismatch,
    text: mismatch ? 'Group may be incorrect — no matching Group found in MES.'
      : group.mesPassQty == null ? 'MES sync failed — quantity is still pending.'
        : 'MES sync failed — showing last available quantity.',
  }
}

function MachineBreakdown({ result, workOrder, processType }) {
  const machines = [...(result.machines ?? [])].sort((left, right) => {
    const leftYield = left.inputQty > 0 ? left.passQty / left.inputQty : Number.POSITIVE_INFINITY
    const rightYield = right.inputQty > 0 ? right.passQty / right.inputQty : Number.POSITIVE_INFINITY
    return leftYield - rightYield ||
      ((right.failQty ?? 0) + (right.testFailQty ?? 0)) - ((left.failQty ?? 0) + (left.testFailQty ?? 0))
  })
  const passOnly = result.machineData === 'PASS_ONLY'
  const systemKey = processType === systems.balance.processType ? 'balance' : 'magnet'
  return <section className="wo-yield-machines">
    <div className="wo-yield-machine-heading">
      <div><small>MACHINE PERFORMANCE</small><h3>Production by machine</h3></div>
      <span>{machines.length} {machines.length === 1 ? 'machine' : 'machines'}</span>
    </div>
    {passOnly && <p>Archived records retain PASS counts by machine. Total Test, Material Fail and TEST FAIL counts are unavailable.</p>}
    <div className="wo-yield-machine-list">
      <div className="wo-yield-machine-columns"><span>Machine</span><span>Group</span><span>Total Test</span>
        <span>PASS</span><span>Material Fail</span><span>TEST FAIL</span><span>Yield</span><span>Details</span></div>
      {machines.map(machine => {
      const yieldRate = machine.inputQty > 0 ? machine.passQty / machine.inputQty * 100 : null
      return <article className="wo-yield-machine-row" key={machine.machineId}>
        <div className="wo-yield-machine-title"><Icon name="machine"/>
          <div><h4>{machine.machineName || machine.machineId}</h4>
            <small>{machine.machineId}</small></div>
        </div>
        <span data-label="Group" className="wo-yield-machine-group">
          {machine.groupNames?.length ? machine.groupNames.join(', ') : '—'}</span>
        <span data-label="Total Test">{formatQty(machine.inputQty)}</span>
        <strong data-label="PASS" className="wo-yield-pass">{formatQty(machine.passQty)}</strong>
        <strong data-label="Material Fail" className="wo-yield-fail">{formatQty(machine.failQty)}</strong>
        <strong data-label="TEST FAIL" className="wo-yield-test-fail">{formatQty(machine.testFailQty)}</strong>
        <strong data-label="Yield" className="wo-yield-machine-rate">
          {yieldRate == null ? '—' : percent.format(yieldRate) + '%'}</strong>
        <a className="wo-yield-machine-details"
          href={`/${systemKey}/machine/${encodeURIComponent(machine.machineId)}/results?${new URLSearchParams({ workOrder })}`}
          onClick={event => {
            if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return
            event.preventDefault()
            navigate(event.currentTarget.getAttribute('href'))
          }}>View details</a>
      </article>
    })}</div>
    {!machines.length && <p>No machine breakdown available.</p>}
  </section>
}

function YieldSummary({ title, result, workOrder, onSynced }) {
  const [syncing, setSyncing] = useState(false)
  const [syncMessage, setSyncMessage] = useState(null)
  const available = result?.state === 'AVAILABLE'
  const yieldShare = available ? Math.min(Math.max(result.yieldPercent ?? 0, 0), 100) : 0
  const ngYieldShare = available ? Math.min(Math.max(result.ngYieldPercent ?? 0, 0), 100) : 0
  const metrics = [['Total Test', result?.inputQty], ['PASS', result?.passQty, 'pass'],
    ['Material Fail', result?.failQty, 'fail'], ['TEST FAIL', result?.testFailQty, 'test-fail'],
    ['Machines', result?.machines?.length]]
  async function syncMes() {
    if (syncing) return
    setSyncing(true)
    setSyncMessage(null)
    const controller = new AbortController()
    const timeout = window.setTimeout(() => controller.abort(), 45000)
    try {
      const response = await rotorApi.syncMachineWorkOrder(workOrder, { signal: controller.signal })
      await onSynced()
      setSyncMessage({ error: false, text: response?.attempted
        ? 'MES sync completed. Latest quantities are shown.'
        : 'Sync was recently requested. Latest available quantities are shown.' })
    } catch (error) {
      setSyncMessage({ error: true, text: error.name === 'AbortError'
        ? 'MES sync timed out. Please try again.'
        : `MES sync failed. ${error.message}` })
    } finally {
      window.clearTimeout(timeout)
      setSyncing(false)
    }
  }

  return <article className={`wo-yield-summary ${title === 'Insert' ? 'wo-yield-insert' : ''}`}>
    <div className="wo-yield-process-heading"><h2>{title}</h2>
      <span>{available ? 'Production data available' : 'No production data'}</span></div>
    <div className="wo-yield-summary-main">
      <div className="wo-yield-rates">
      <div className={`wo-yield-rate ${available ? 'has-results' : ''}`}
        style={{ '--yield-share': `${yieldShare}%` }}>
        <div><span>Test Yield</span>
          <strong>{available ? percent.format(result.yieldPercent) + '%' : '—'}</strong>
        </div>
      </div>
      <div className={`wo-yield-rate wo-yield-ng-rate ${result?.ngYieldPercent != null ? 'has-results' : ''}`}
        style={{ '--yield-share': `${ngYieldShare}%` }}>
        <div><span>Pass Yield</span>
          <strong>{result?.ngYieldPercent != null ? percent.format(result.ngYieldPercent) + '%' : '—'}</strong>
        </div>
      </div>
      </div>
      <dl className="wo-yield-summary-metrics">{metrics.map(([label, count, kind]) => <div key={label}>
        <dt>{kind && <i className={`wo-yield-dot ${kind}`} aria-hidden="true"/>}{label}</dt>
        <dd>{formatQty(count)}{label !== 'Machines' && count != null && <small> pcs</small>}</dd>
      </div>)}</dl>
    </div>
    {!!result?.mesGroups?.length && <section className="wo-yield-mes-groups" aria-label={`${title} MES output by group`}>
      <div className="wo-yield-mes-head"><small>MES OUTPUT BY GROUP</small><div>
        <span>Latest synchronized quantity</span>
        <button type="button" disabled={syncing} onClick={syncMes}>
          <Icon name="refresh" size={13}/>{syncing ? 'Syncing…' : 'Sync MES'}
        </button>
      </div></div>
      <ul>{result.mesGroups.map(group => {
        const feedback = mesGroupFeedback(group)
        return <li key={group.groupName}><div>
          <span>{group.groupName}</span>
          <strong>{group.mesPassQty == null ? 'Pending' : <>{formatQty(group.mesPassQty)} <small>pcs</small></>}</strong>
        </div>{feedback && <p className={feedback.mismatch ? 'is-error' : 'is-warning'} role="status">{feedback.text}</p>}
        </li>
      })}</ul>
      {syncMessage && <p className={`wo-yield-sync-message ${syncMessage.error ? 'is-error' : ''}`} role="status">
        {syncMessage.text}</p>}
    </section>}
    <div className="wo-yield-times">
      <div><Icon name="clock" size={17}/><span>Started<strong>{formatDateTime(result?.startedAt)}</strong></span></div>
      <div><Icon name="clock" size={17}/><span>Latest output<strong>{formatDateTime(result?.latestOutputAt)}</strong></span></div>
    </div>
    {!available && <p>{result?.state === 'ARCHIVED_SERIAL_HISTORY'
      ? 'Archived serial history is needed to count unique pieces across operations.'
      : 'No production results for this process.'}</p>}
  </article>
}

function ProcessDetails({ title, result, workOrder, processType }) {
  const available = result?.state === 'AVAILABLE'
  return <section className={`wo-yield-detail ${title === 'Insert' ? 'wo-yield-insert' : ''}`}>
    <header className="wo-yield-detail-head">
      <div><small>{title.toUpperCase()} DETAILS</small><h2>{title} production performance</h2>
        <p>Latest result of each serial, attributed to the machine that reported it.</p></div>
      <strong>{available ? percent.format(result.yieldPercent) + '%' : '—'}<span>Yield</span></strong>
    </header>
    {available ? <>
      <MachineBreakdown result={result} workOrder={workOrder} processType={processType}/>
    </> : <p className="wo-yield-empty">No production details for this process.</p>}
  </section>
}

export default function WorkOrderYield() {
  const workOrder = new URLSearchParams(window.location.search).get('workOrder')?.trim() ?? ''
  const [draft, setDraft] = useState(workOrder)
  const { data, loading, error, reload } = useApiResource(
    options => workOrder ? rotorApi.workOrderYield(workOrder, options) : Promise.resolve(null),
    [workOrder],
  )
  useEffect(() => {
    if (!workOrder) return undefined
    const refresh = () => { if (document.visibilityState === 'visible') reload() }
    const visibilityChanged = () => { if (document.visibilityState === 'visible') reload() }
    const timer = window.setInterval(refresh, 30000)
    document.addEventListener('visibilitychange', visibilityChanged)
    return () => {
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', visibilityChanged)
    }
  }, [workOrder, reload])

  function search(event) {
    event.preventDefault()
    const value = draft.trim()
    if (!value) return
    if (value === workOrder) {
      if (!loading) reload()
      return
    }
    navigate(`/wo-yield?${new URLSearchParams({ workOrder: value })}`)
  }

  return <section className="wo-yield">
    <div className="wo-yield-title-row"><div className="page-title"><div><span><h1>WO Yield</h1>
      <p>Compare Balance and Insert results for the same work order.</p>
    </span></div></div><button type="button" className="retention-open"
      onClick={() => navigate('/retention')}>WO Retention</button></div>
    <form className="wo-yield-search" onSubmit={search} role="search">
      <label htmlFor="wo-yield-search">Work order</label>
      <div><input id="wo-yield-search" value={draft} maxLength={100}
        placeholder="Enter WO number" required onChange={event => setDraft(event.target.value)}/>
      <button type="submit"><Icon name="search" size={18}/>Search WO</button></div>
    </form>
    {workOrder && loading && <p role="status">Loading results for WO {workOrder}…</p>}
    {workOrder && !loading && error && <p role="alert">Could not load WO yield. {error}</p>}
    {workOrder && !loading && !error && !data && <p role="status">Work order {workOrder} was not found.</p>}
    {data && !error && <div className="wo-yield-report" aria-busy={loading}>
      <section className="wo-yield-identity">
        <div><small>WORK ORDER</small><h2>{data.workOrder}</h2>
          <p>{data.model ? `Model ${data.model}` : 'Model not available'}</p></div>
        <div><small>TARGET QUANTITY</small><strong>{formatQty(data.targetQty)} <span>pcs</span></strong></div>
      </section>
      <div className="wo-yield-definition">Yield uses one latest result per serial within each process.
        <span>PASS ÷ tested pieces × 100</span></div>
      <div className="wo-yield-definition wo-yield-ng-definition">
        <span>Pass Yield = (Total Test − Material Fail) ÷ Target × 100</span>
      </div>
      <div className="wo-yield-summary-grid">
        {processes.map(({ type, title }) => <YieldSummary key={type} title={title}
          workOrder={data.workOrder} onSynced={reload}
          result={data.processes.find(process => process.processType === type)}/>)}
      </div>
      <div className="wo-yield-detail-list">
        {processes.map(({ type, title }) => <ProcessDetails key={type} title={title}
          workOrder={data.workOrder} processType={type}
          result={data.processes.find(process => process.processType === type)}/>)}
      </div>
      <MesArchivePanel workOrder={data.workOrder}/>
    </div>}
  </section>
}
