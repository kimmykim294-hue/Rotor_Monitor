import WorkOrderLink from './WorkOrderLink.jsx'
import { useEffect, useRef, useState } from 'react'
import { lazy, Suspense } from 'react'
const RankingHistory = lazy(() => import('./RankingHistory.jsx'))
import { rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { utcPeriod } from '../utils/productionPeriod.js'
import './MachineOperatorPerformanceMock.css'
import './OperatorRankingMock.css'
import './OperatorDetailMock.css'

const periods = [['day', 'Today', 1], ['week', 'Last 7 days', 7], ['month', 'Last 30 days', 30]]
const filtersFor = (days, processType) => ({ ...utcPeriod(days), processType })

function OperatorPodium({ items, onSelect }) {
  return <ol className="operator-podium" aria-label="Top three operators">
    {items.map(item => <li key={item.operatorId} className={`operator-podium-place place-${item.rank}`}>
      <button type="button" onClick={() => onSelect(item)} aria-label={`Rank ${item.rank}, operator ${item.operatorId}, ${Number(item.totals.output).toLocaleString()} PASS. View details`}>
        {item.rank === 1 && <span className="operator-podium-crown" aria-hidden="true">♛</span>}
        <span className="operator-podium-avatar" aria-hidden="true"><i/></span>
        <strong>OP {item.operatorId}</strong>
        <span className="operator-podium-output">{Number(item.totals.output).toLocaleString()} <small>PASS</small></span>
        <span className="operator-podium-yield">{Number(item.totals.yieldPercent).toFixed(1)}% <small>Test Yield</small></span>
        <span className="operator-podium-step" aria-hidden="true">{item.rank}</span>
      </button>
    </li>)}
  </ol>
}

function Metric({ label, value, note, primary = false }) {
  return <div className={primary ? 'is-primary' : ''}><span>{label}</span><strong>{value}</strong><small>{note}</small></div>
}

function WorkOrderTeam({ workOrder, filters, selectedOperator }) {
  const resource = useApiResource(options => rotorApi.workOrderOperators(workOrder, filters, options),
    [workOrder, filters.from, filters.to, filters.processType])
  if (resource.loading) return <div className="op-team-state">Loading production team…</div>
  if (resource.error) return <div className="op-team-state is-error">{resource.error}</div>
  const data = resource.data
  if (!data?.items?.length) return <div className="op-team-state">No operator contribution in this period.</div>
  return <div className="op-wo-team"><div className="op-wo-team-head"><strong>Operators in this WO</strong><span>{Number(data.output || 0).toLocaleString()} total PASS output · {Number(data.unassignedOutput ?? 0).toLocaleString()} unassigned</span></div>{data.items.map(item => <div className={item.operatorId === selectedOperator ? 'is-current' : ''} key={item.operatorId}><span><i/>{item.operatorId === selectedOperator ? `OP ${item.operatorId} · Selected` : `OP ${item.operatorId}`}</span><strong>{Number(item.totals.output).toLocaleString()} <small>PASS</small></strong><em>{Number(item.contributionPercent).toFixed(1)}%</em></div>)}</div>
}

function OperatorDetailModal({ operatorId, filters, onClose }) {
  const [page, setPage] = useState(1)
  const [expandedWo, setExpandedWo] = useState('')
  const resource = useApiResource(options => rotorApi.operatorPerformance(operatorId,
    { ...filters, page, pageSize: 20 }, options), [operatorId, filters.from, filters.to, filters.processType, page])
  const data = resource.data
  const totals = data?.totals
  return <div className="op-detail-backdrop" role="presentation" onMouseDown={event => event.target === event.currentTarget && onClose()}><section className="op-detail-modal" role="dialog" aria-modal="true" aria-labelledby="op-detail-title">
    <header><div className="op-profile"><span className="op-profile-avatar">OP</span><div><small>OPERATOR PERFORMANCE</small><h2 id="op-detail-title">{operatorId}</h2><p>Combined production contribution across all machines</p></div></div><div className="op-modal-actions"><span>LIVE PRODUCTION DATA</span><button type="button" onClick={onClose} aria-label="Close operator details">×</button></div></header>
    {resource.loading && !data ? <div className="op-modal-state">Loading operator performance…</div> : resource.error && !data ? <div className="op-modal-state is-error"><div><strong>Unable to load operator details</strong><span>Please close this window and try again.</span></div></div> : data && <>
      <div className="op-detail-summary"><Metric primary label="PASS Output" value={`${Number(totals.output).toLocaleString()} pcs`} note="Latest accepted serial output"/><Metric label="Total Test" value={Number(totals.totalTest).toLocaleString()} note="All test attempts"/><Metric label="Test Yield" value={`${Number(totals.yieldPercent).toFixed(1)}%`} note="PASS attempts ÷ Total Test"/><Metric label="Work Orders" value={data.workOrderCount} note="WO contributed to"/></div>
      <div className="op-detail-section-head"><div><small>WORK ORDER CONTRIBUTION</small><h3>Where this operator produced</h3></div><span><i/> Select a work order to see the production team</span></div>
      <div className="op-wo-list">{data.workOrders.items.map(item => { const expanded = expandedWo === item.workOrder; return <article className={`op-wo-card ${expanded ? 'is-expanded' : ''}`} key={item.workOrder}><button type="button" className="op-wo-toggle" aria-expanded={expanded} onClick={() => setExpandedWo(expanded ? '' : item.workOrder)}><span className="op-wo-main"><small>WORK ORDER</small><strong><WorkOrderLink value={item.workOrder}/></strong><em>{item.model || 'Model not supplied'}</em></span><span className="op-wo-machine"><small>MACHINES</small><strong>{item.machines.join(', ') || '—'}</strong></span><span className="op-wo-output"><small>MY OUTPUT</small><strong>{Number(item.totals.output).toLocaleString()}</strong><em>{Number(item.contributionPercent).toFixed(1)}% of WO output</em></span><span className="op-wo-yield"><small>TEST YIELD</small><strong>{Number(item.totals.yieldPercent).toFixed(1)}%</strong><em>{Number(item.totals.totalTest).toLocaleString()} tested</em></span><span className="op-wo-people"><small>TEAM</small><strong>{item.operatorCount}</strong><em>operators</em></span><i aria-hidden="true"/></button><div className="op-wo-progress"><span style={{ width: `${Math.min(100, Number(item.contributionPercent))}%` }}/></div>{expanded && <div className="op-wo-expanded"><div className="op-wo-result-cards"><div><span>PASS Attempts</span><strong>{item.totals.passAttempts}</strong></div><div><span>Material Fail</span><strong>{item.totals.materialFailAttempts}</strong></div><div><span>TEST FAIL</span><strong>{item.totals.testFailAttempts}</strong></div></div><WorkOrderTeam workOrder={item.workOrder} filters={filters} selectedOperator={operatorId}/></div>}</article> })}</div>
      {data.workOrders.total > data.workOrders.pageSize && <nav className="op-wo-pagination" aria-label="Work order pages">
        <button type="button" disabled={page === 1} onClick={() => setPage(page - 1)}>Previous</button>
        <span> Page {page} of {Math.max(1, Math.ceil(data.workOrders.total / data.workOrders.pageSize))} </span>
        <button type="button" disabled={page * data.workOrders.pageSize >= data.workOrders.total} onClick={() => setPage(page + 1)}>Next</button>
      </nav>}
    </>}
  </section></div>
}

export default function OperatorRanking({ processType, selectedPeriod, periodLabel, partialHistory = false }) {
  const historyDialog = useRef(null)
  const [showHistory, setShowHistory] = useState(false)
  const [period, setPeriod] = useState('day')
  const [selectedOperator, setSelectedOperator] = useState(null)
  const days = periods.find(item => item[0] === period)?.[2] ?? 1
  const resource = useApiResource(options => rotorApi.operatorLeaderboard({
    ...(selectedPeriod ? { from: selectedPeriod.from, to: selectedPeriod.to } : filtersFor(days, processType)),
    processType, limit: 4,
  }, options), [days, processType, selectedPeriod?.from, selectedPeriod?.to])
  const reload = resource.reload
  useEffect(() => {
    if (selectedPeriod) return
    const timer = setInterval(reload, 60_000)
    return () => clearInterval(timer)
  }, [reload, selectedPeriod])
  const filters = resource.data?.period
  const ranked = resource.data?.items ?? []
  const openOperator = item => setSelectedOperator({ id: item.operatorId, filters })
  const leaderOutput = Math.max(1, ...ranked.map(item => Number(item.totals.output)))
  return <section className="mop-card mop-ranking mop-ranking-dashboard">
    <div className="mop-card-head" style={{flexWrap:'wrap'}}><div><small>OPERATOR LEADERBOARD</small><h3>Highest production output</h3><p>Latest accepted PASS output combined across all machines.</p></div>
      <button type="button" className="ranking-preview-button" onClick={() => { setShowHistory(true); historyDialog.current.showModal() }}>Ranking History</button>
    </div>
    <dialog className="ranking-preview" ref={historyDialog} onClose={() => setShowHistory(false)} aria-label="Ranking History">
      <form method="dialog"><button aria-label="Close history">×</button></form>
      {showHistory && <Suspense fallback={<p role="status">Loading history...</p>}><RankingHistory key={processType} processType={processType}/></Suspense>}
    </dialog>
    {selectedPeriod ? <div className="mop-ranking-controls"><p>{periodLabel}{partialHistory ? ' · Archived operator details are unavailable; ranking may be incomplete.' : ''}</p></div>
      : <div className="mop-ranking-controls"><div className="mop-period" role="group" aria-label="Ranking period">{periods.map(([value, label]) => <button key={value} aria-pressed={period === value} onClick={() => setPeriod(value)}>{label}</button>)}</div></div>}
    {resource.loading && !resource.data ? <div className="mop-ranking-state">Loading operator ranking…</div> : resource.error && !resource.data ? <div className="mop-ranking-state is-error">{resource.error}</div> : ranked.length === 0 ? <div className="mop-ranking-state">No operator production in this period.</div> : <><OperatorPodium items={ranked.filter(item => item.rank <= 3)} onSelect={openOperator}/>
    {ranked.some(item => item.rank > 3) && <ol className="operator-standings">
      {ranked.filter(item => item.rank > 3).map(item => {
        const output = Number(item.totals.output)
        return <li key={item.operatorId}>
          <button type="button" className={item.rank === 1 ? 'is-leading' : ''}
            onClick={() => openOperator(item)}>
            <span className="operator-standing-place" aria-label={`Rank ${item.rank}`}>{item.rank}</span>
            <span className="operator-standing-name">
              {item.rank === 1 && <small>Top operator</small>}
              <strong>OP {item.operatorId}</strong>
            </span>
            <span className="operator-standing-metric"><strong>{output.toLocaleString()}</strong><small>PASS output</small></span>
            <span className="operator-standing-metric"><strong>{Number(item.totals.yieldPercent).toFixed(1)}%</strong><small>Test Yield</small></span>
            <span className="operator-standing-arrow" aria-hidden="true">›</span>
            <span className="operator-standing-track" aria-hidden="true"><i style={{ width: `${output / leaderOutput * 100}%` }}/></span>
          </button>
        </li>
      })}
    </ol>}</>}
    <p className="operator-standing-note">Ranked by PASS output across all machines.</p>
    {selectedOperator && <OperatorDetailModal operatorId={selectedOperator.id} filters={selectedOperator.filters} onClose={() => setSelectedOperator(null)}/>}
  </section>
}
