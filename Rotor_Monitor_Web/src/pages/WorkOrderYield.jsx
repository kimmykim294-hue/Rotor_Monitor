import { useEffect, useRef, useState } from 'react'
import { rotorApi, formatDateTime, formatOpCycleTime } from '../api/rotorApi.js'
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
        <span>PASS</span><span>Material Fail</span><span>TEST FAIL</span><span>Avg. OP Cycle Time</span>
        <span>Yield</span><span>Details</span></div>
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
        <span data-label="Avg. OP Cycle Time">{formatOpCycleTime(machine.averageOpCycleTimeSeconds)}</span>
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

function WeightYield({ result }) {
  if (!result.totalTest) return <span>&mdash;</span>
  const rate = 100 * result.passQty / result.totalTest
  return <div className="weight-share">
    <span aria-hidden="true"><i style={{ width: rate + '%' }}/></span>
    {percent.format(rate)}%
  </div>
}

function GroupYieldDialog({ workOrder, processType, title, groupBy, close }) {
  const byAngle = groupBy === 'ang'
  const label = byAngle ? 'Ang' : 'Gav'
  const groupName = byAngle ? 'angle' : 'weight group'
  const dialog = useRef(null)
  const { data, loading, error, reload } = useApiResource(
    async options => {
      const response = await rotorApi.weightDistribution(workOrder, processType, groupBy, options)
      if (response.processType !== processType || (response.groupBy ?? 'gav') !== groupBy)
        throw new Error(label + ' groups unavailable for this process.')
      return response
    }, [workOrder, processType, groupBy])
  const groupCount = data?.groupCount ?? data?.weightGroupCount
  useEffect(() => {
    const element = dialog.current
    element.showModal()
    return () => element.close()
  }, [])

  return <dialog ref={dialog} className="weight-dialog" aria-labelledby="weight-title" onCancel={close}>
    <header>
      <div><small>{title} &middot; WO {workOrder}</small>
        <h2 id="weight-title">Yield by {byAngle ? 'Angle' : 'Weight Group'}</h2>
      </div>
      <button type="button" onClick={reload} disabled={loading}><Icon name="refresh" size={16}/>Refresh</button>
      <button type="button" aria-label="Close" onClick={close}>&times;</button>
    </header>
    {loading && <p role="status">Loading {label} groups...</p>}
    {error && <p role="alert">{error}</p>}
    {data?.state === 'ARCHIVED_SERIAL_HISTORY' && <p>Serial history has been archived. {label} groups are unavailable.</p>}
    {data?.state === 'NO_DATA' && <p>No {title} results for this work order.</p>}
    {data?.state === 'AVAILABLE' && <>
      <div className="weight-caption">
        <strong>{groupCount
          ? formatQty(groupCount) + ' ' + groupName + (groupCount === 1 ? '' : 's')
          : 'No ' + label + ' recorded'}</strong>
        <span>Latest result per serial</span>
      </div>
      <div className="weight-scroll">
        <table>
          <thead><tr><th>{label}</th><th>Total Test</th><th>PASS</th><th>Material Fail</th><th>Test Fail</th><th>Yield</th></tr></thead>
          <tbody>{data.groups.map(row => <tr key={row[groupBy] ?? 'missing'}>
            <th scope="row"><span className={row[groupBy] == null ? 'weight-missing' : 'weight-code'}>
              {row[groupBy] == null ? 'No ' + label : row[groupBy] + (byAngle ? '\u00b0' : '')}
            </span></th>
            <td data-label="Total Test">{formatQty(row.totalTest)}</td>
            <td data-label="PASS">{formatQty(row.passQty)}</td>
            <td data-label="Material Fail">{formatQty(row.failQty)}</td>
            <td data-label="Test Fail">{formatQty(row.testFailQty)}</td>
            <td><WeightYield result={row}/></td>
          </tr>)}</tbody>
          <tfoot><tr><th scope="row">Total</th>
            <td data-label="Total Test">{formatQty(data.totalTest)}</td>
            <td data-label="PASS">{formatQty(data.passQty)}</td>
            <td data-label="Material Fail">{formatQty(data.failQty)}</td>
            <td data-label="Test Fail">{formatQty(data.testFailQty)}</td>
            <td><WeightYield result={data}/></td>
          </tr></tfoot>
        </table>
      </div>
    </>}
  </dialog>
}

function YieldSummary({ processType, title, result, workOrder }) {
  const [groupBy, setGroupBy] = useState(null)
  const [selectedPart, setSelectedPart] = useState(null)
  const available = result?.state === 'AVAILABLE'
  const yieldShare = available ? Math.min(Math.max(result.yieldPercent ?? 0, 0), 100) : 0
  const ngYieldShare = available ? Math.min(Math.max(result.ngYieldPercent ?? 0, 0), 100) : 0
  const metrics = [['Total Test', result?.inputQty], ['PASS', result?.passQty, 'pass'],
    ['Material Fail', result?.failQty, 'fail'], ['TEST FAIL', result?.testFailQty, 'test-fail'],
    ['Machines', result?.machines?.length]]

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
        <div><span>Material Yield</span>
          <strong>{result?.ngYieldPercent != null ? percent.format(result.ngYieldPercent) + '%' : '—'}</strong>
        </div>
      </div>
      </div>
      <dl className="wo-yield-summary-metrics">{metrics.map(([label, count, kind]) => <div key={label}>
        <dt>{kind && <i className={`wo-yield-dot ${kind}`} aria-hidden="true"/>}{label}</dt>
        <dd>{formatQty(count)}{label !== 'Machines' && count != null && <small> pcs</small>}</dd>
      </div>)}
        {available && ['gav', 'ang'].map(field => <div className="weight-action" key={field}>
          <dt>{field === 'ang' ? 'Angle Groups (Ang)' : 'Weight Groups (Gav)'}</dt>
          <dd><button type="button" aria-haspopup="dialog" aria-label={title + (field === 'ang' ? ' yield by angle' : ' yield by weight group')} onClick={() => setGroupBy(field)}>
            View yield <span aria-hidden="true">&rsaquo;</span>
          </button></dd>
        </div>)}
      </dl>
    </div>
    {groupBy && <GroupYieldDialog groupBy={groupBy} processType={processType} title={title} workOrder={workOrder} close={() => setGroupBy(null)}/>}
    <div className="wo-yield-times">
      <div><Icon name="clock" size={17}/><span>Started<strong>{formatDateTime(result?.startedAt)}</strong></span></div>
      <div><Icon name="clock" size={17}/><span>Latest output<strong>{formatDateTime(result?.latestOutputAt)}</strong></span></div>
    </div>
    {available && (result.parts?.length ?? 0) > 0 && <div className="wo-yield-summary-parts">
      <div><span>PARTS IN THIS PROCESS</span><small>{result.parts.length} part{result.parts.length === 1 ? '' : 's'}</small></div>
      <div className="wo-yield-part-buttons">
        {result.parts.map(part => <button type="button" key={part.partNo}
          onClick={() => setSelectedPart(part)}><i/><span><strong>{part.partNo}</strong>
            <small>{part.partName || 'Part name not available'}</small>
            <span className="wo-yield-part-mes"><small>MES SENT</small>
              <b>{formatQty(part.mesSentQty)} pcs</b></span></span>
          <span className="wo-yield-part-quick-rates">
            <span><small>Test Yield</small><strong>{percent.format(part.yieldPercent)}%</strong></span>
            <span><small>Material Yield</small><strong>{part.ngYieldPercent == null
              ? '—' : `${percent.format(part.ngYieldPercent)}%`}</strong></span>
          </span><b aria-hidden="true">›</b></button>)}
      </div>
    </div>}
    {available && !(result.parts?.length ?? 0) && <p className="wo-yield-parts-unavailable">
      {result.machineData === 'PASS_ONLY'
        ? 'Part-level yield is unavailable after detailed serial history has been archived.'
        : 'Part-level yield is unavailable because these results do not contain a Part No.'}</p>}
    {!available && <p>{result?.state === 'ARCHIVED_SERIAL_HISTORY'
      ? 'Archived serial history is needed to count unique pieces across operations.'
      : 'No production results for this process.'}</p>}
    {selectedPart && <PartYieldModal part={selectedPart} processTitle={title}
      close={() => setSelectedPart(null)}/>}
  </article>
}

function PartYieldModal({ part, processTitle, close }) {
  useEffect(() => {
    const escape = event => { if (event.key === 'Escape') close() }
    document.addEventListener('keydown', escape)
    return () => document.removeEventListener('keydown', escape)
  }, [close])
  const testShare = Math.min(Math.max(part.yieldPercent ?? 0, 0), 100)
  const passShare = Math.min(Math.max(part.ngYieldPercent ?? 0, 0), 100)
  const productionShare = part.targetQty > 0
    ? Math.min(Math.max(part.passQty * 100 / part.targetQty, 0), 100) : 0
  const mesShare = part.targetQty > 0
    ? Math.min(Math.max(part.mesSentQty * 100 / part.targetQty, 0), 100) : 0
  return <div className="wo-yield-modal-backdrop" role="presentation" onMouseDown={event => {
    if (event.target === event.currentTarget) close()
  }}>
    <section className="wo-yield-part-modal" role="dialog" aria-modal="true" aria-labelledby="part-yield-title">
      <header><div><span>{processTitle.toUpperCase()} · PART YIELD</span>
        <h2 id="part-yield-title">{part.partNo}</h2><p>{part.partName || 'Part name not available'}</p></div>
        <button type="button" aria-label="Close part yield details" onClick={close}>×</button></header>
      <div className="wo-yield-modal-overview">
        <div className="wo-yield-part-target"><span><small>PRODUCTION PLAN</small>PART TARGET</span>
          <strong>{part.targetQty == null ? 'Unavailable' : <>{formatQty(part.targetQty)} <small>pcs</small></>}</strong></div>
      </div>
      <div className="wo-yield-modal-rates">
        <div className="wo-yield-modal-section-label"><span>QUALITY</span>
          <small>Latest result per serial</small></div>
        <div className="wo-yield-modal-rate-card"><div className="wo-yield-modal-rate"
          style={{ '--part-share': `${testShare}%` }}><div>
          <span>Test Yield</span><strong>{percent.format(part.yieldPercent)}%</strong>
          <small>PASS ÷ Total Test</small></div></div><p>Testing performance</p></div>
        <div className="wo-yield-modal-rate-card pass"><div className="wo-yield-modal-rate pass"
          style={{ '--part-share': `${passShare}%` }}><div>
          <span>Material Yield</span><strong>{part.ngYieldPercent == null
            ? '—' : `${percent.format(part.ngYieldPercent)}%`}</strong>
          <small>Target − Material Fail</small></div></div><p>Material quality</p></div>
      </div>
      <section className="wo-yield-progress-section">
        <div className="wo-yield-modal-section-label"><span>PROGRESS</span>
          <small>Compared with Part Target</small></div>
        <div className="wo-yield-progress-grid">
          <div className="wo-yield-progress-card production">
            <div><span><i/>Production PASS</span><strong>{formatQty(part.passQty)}
              {part.targetQty != null && <small> / {formatQty(part.targetQty)} pcs</small>}</strong></div>
            <div className="wo-yield-progress-track"><i style={{ width: `${productionShare}%` }}/></div>
            <p><strong>{part.targetQty > 0 ? `${percent.format(part.passQty * 100 / part.targetQty)}%` : '—'}</strong>
              <span>of target produced</span></p>
          </div>
          <div className="wo-yield-progress-card mes">
            <div><span><i/>MES Confirmed</span><strong>{formatQty(part.mesSentQty)}
              {part.targetQty != null && <small> / {formatQty(part.targetQty)} pcs</small>}</strong></div>
            <div className="wo-yield-progress-track"><i style={{ width: `${mesShare}%` }}/></div>
            <p><strong>{part.targetQty > 0 ? `${percent.format(part.mesSentQty * 100 / part.targetQty)}%` : '—'}</strong>
              <span>successfully sent</span></p>
            <div className="wo-yield-progress-groups"><small>MES GROUP</small>{part.mesGroups?.length
              ? <span>{part.mesGroups.map(group => <b key={group}>{group}</b>)}</span>
              : <em>Not available</em>}</div>
          </div>
        </div>
      </section>
      <dl className="wo-yield-modal-metrics">
        <div><dt>Total Test</dt><dd>{formatQty(part.inputQty)}</dd></div>
        <div><dt><i className="wo-yield-dot pass"/>PASS</dt><dd>{formatQty(part.passQty)}</dd></div>
        <div><dt><i className="wo-yield-dot fail"/>Material Fail</dt><dd>{formatQty(part.failQty)}</dd></div>
        <div><dt><i className="wo-yield-dot test-fail"/>TEST FAIL</dt><dd>{formatQty(part.testFailQty)}</dd></div>
      </dl>
      <section className="wo-yield-part-machine-section">
        <div className="wo-yield-part-machine-heading"><div><span>MACHINE PERFORMANCE</span>
          <h3>Machines producing this part</h3></div><strong>{part.machines.length}
            <small>{part.machines.length === 1 ? ' machine' : ' machines'}</small></strong></div>
        {part.machines.length > 0 ? <div className="wo-yield-part-machine-list">
          <div className="wo-yield-part-machine-columns"><span>Machine</span><span>Total Test</span>
            <span>PASS</span><span>Material Fail</span><span>TEST FAIL</span><span>Yield</span></div>
          {part.machines.map(machine => <article key={machine.machineId}>
            <div><Icon name="machine" size={17}/><span><strong>{machine.machineName || machine.machineId}</strong>
              <small>{machine.machineId}</small></span></div>
            <span data-label="Total Test">{formatQty(machine.inputQty)}</span>
            <strong data-label="PASS" className="wo-yield-pass">{formatQty(machine.passQty)}</strong>
            <strong data-label="Material Fail" className="wo-yield-fail">{formatQty(machine.failQty)}</strong>
            <strong data-label="TEST FAIL" className="wo-yield-test-fail">{formatQty(machine.testFailQty)}</strong>
            <strong data-label="Yield">{machine.inputQty > 0
              ? `${percent.format(machine.passQty * 100 / machine.inputQty)}%` : '—'}</strong>
          </article>)}
        </div> : <p className="wo-yield-part-machine-empty">No machine data available for this part.</p>}
      </section>
    </section>
  </div>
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
        <span>Material Yield = (Σ Part Target − Σ Material Fail) ÷ Σ Part Target × 100</span>
      </div>
      <div className="wo-yield-summary-grid">
        {processes.map(({ type, title }) => <YieldSummary key={type} processType={type} title={title}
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
