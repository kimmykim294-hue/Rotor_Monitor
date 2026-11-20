import { usePageState } from '../hooks/usePageState.js'
import { useState } from 'react'
import { Icon, PageTitle, LogTable } from '../components/Dashboard.jsx'
import { formatDateTime, rotorApi, toLogRow } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import MesArchivePanel from '../components/MesArchivePanel.jsx'
import { systems } from '../data/dashboardData.js'
import { workOrderQuantitySource } from '../utils/workOrderQuantity.js'
import { readWorkOrderRoute, workOrderRoute } from '../utils/workOrderRoute.js'

const PAGE_SIZE = 50

function QuantitySourceNote({order}) {
 const source=workOrderQuantitySource(order)
 return <div className="wo-quantity-source">
  <span>{source.hasMes?`Last MES sync: ${order.mesSyncedAt?formatDateTime(order.mesSyncedAt):'Time unavailable'}`:'MES quantity unavailable · using Local latest PASS'}{source.hasMes&&order.mesGroupName?` · Group: ${order.mesGroupName}`:''}</span>
  {order.mesSyncError&&<span className="wo-source-warning" role="status">{source.hasMes?'MES update failed · showing the last synced MES quantity.':'MES update failed.'} {order.mesSyncError}</span>}
 </div>
}

function ProductionRecords({ order, results, loading, error, page, onPageChange, onOpenRecord, searchDraft, onSearchDraftChange, onSearch, onClearSearch, appliedSearch, resultFilter, onResultFilterChange, sortOrder, onSortOrderChange }) {
  const archived = order.status === 'ARCHIVED'
  const rows = (results?.items || []).map(toLogRow)
  const hasNext = results?.hasMore === true
  const filtered = !!appliedSearch || !!resultFilter

  return <section className="wo-records">
    <div className="wo-record-head"><div><h3>Production Records</h3><p>{archived ? 'Serial-level records were removed after the retention period' : `Individual production attempts, ${sortOrder} first`}</p></div><span>{archived ? 'Archived' : loading ? 'Loading records…' : `${rows.length.toLocaleString()} records on this page`}</span></div>
    {archived ? <div className="wo-empty"><p>The permanent production summary remains available above.</p></div> : <>
      <div className="wo-records-tools"><form onSubmit={onSearch} role="search" aria-label="Search production records"><label><Icon name="search" size={17}/><input aria-label="Serial number or machine ID" placeholder="Exact serial number or machine ID" value={searchDraft} onChange={event => onSearchDraftChange(event.target.value)} maxLength={200}/></label><button type="submit">Search</button></form><label className="wo-records-filter">Result<select aria-label="Filter by result" value={resultFilter} onChange={event => onResultFilterChange(event.target.value)}><option value="">All results</option><option value="PASS">PASS</option><option value="FAIL">FAIL</option></select></label><label className="wo-records-filter">Sort<select aria-label="Sort production records" value={sortOrder} onChange={event => onSortOrderChange(event.target.value)}><option value="newest">Newest first</option><option value="oldest">Oldest first</option></select></label>{filtered && <button type="button" className="wo-records-clear" onClick={onClearSearch}>Clear filters</button>}</div>
      <p className="wo-records-hint">Search checks the full WO history using an exact serial or machine ID. The summary above always shows the whole WO.</p>
      {error && !loading && <p className="wo-records-message" role="alert">Could not load records: {error}</p>}
      {loading && !results && <p className="wo-records-message" role="status">Loading page {page}…</p>}
      {!loading && !error && results && rows.length === 0 && <p className="wo-records-message">{filtered ? 'No records match these filters.' : 'No individual production records on this page.'}</p>}
      {rows.length > 0 && <LogTable rows={rows} onOpenRecord={onOpenRecord} showMachine/>}
      {(rows.length > 0 || page > 1) && <nav className="wo-records-pager" aria-label="Production record pages">
        <span aria-live="polite">{loading ? `Loading page ${page}…` : results?.total != null ? `Showing ${rows.length ? (page - 1) * PAGE_SIZE + 1 : 0}–${rows.length ? (page - 1) * PAGE_SIZE + rows.length : 0} of ${results.total.toLocaleString()} ${filtered ? 'matching ' : ''}records` : `${rows.length.toLocaleString()} records on this page`}</span>
        <div><button type="button" disabled={page <= 1 || loading} onClick={() => onPageChange(page - 1)}>Previous</button><span>Page <b>{page}</b>{results?.totalPages != null && <> of <b>{Math.max(1, results.totalPages)}</b></>}</span><button type="button" disabled={!hasNext || loading} onClick={() => onPageChange(page + 1)}>Next</button></div>
      </nav>}
    </>}
  </section>
}

function LiveWorkOrderDashboard({ order, results, resultsLoading, resultsError, page, onPageChange, onOpenRecord, searchDraft, onSearchDraftChange, onSearch, onClearSearch, appliedSearch, resultFilter, onResultFilterChange, sortOrder, onSortOrderChange }) {
  const source=workOrderQuantitySource(order)
  const progress = Math.min(100, Number(order.progressPercent || 0))
  const passingPieces = Number(order.currentPassQty ?? order.actualQty ?? 0)
  const failingPieces = Number(order.currentFailQty ?? 0)
  const testAttempts = Number(order.passAttemptQty ?? 0) + Number(order.failAttemptQty ?? 0)
  const repeatTests = Math.max(0, testAttempts - passingPieces - failingPieces)
  const currentPassRate = passingPieces + failingPieces > 0 ? passingPieces / (passingPieces + failingPieces) * 100 : 0
  return <div className="wo-dashboard">
    <section className="wo-banner"><div><span className={'wo-state ' + order.status.toLowerCase()}><i/>{order.status}</span><h2>{order.workOrder}</h2><p>Model {order.model} · Production summary by work order</p></div><div className="wo-progress" style={{ '--progress': `${progress}%` }}><span><strong>{progress.toFixed(0)}</strong><small>%</small></span></div><div className="wo-progress-copy"><small>{source.progressLabel}</small><strong>{order.actualQty.toLocaleString()} <span>/ {order.targetQty.toLocaleString()} pcs</span></strong><i><b style={{ width: `${progress}%` }}/></i></div></section>
    <section className="wo-kpis"><article><span>Target quantity</span><strong>{order.targetQty.toLocaleString()}<small>pcs</small></strong></article><article><span>{source.label}</span><strong>{order.actualQty.toLocaleString()}<small>pcs</small></strong><p>{source.hasMes?'Latest quantity received from MES':'Unique serials whose latest Local result is PASS'}</p></article><article><span>Remaining</span><strong>{order.remainingQty.toLocaleString()}<small>pcs</small></strong><p>{source.remainingLabel}</p></article><article><span>Test pass rate</span><strong>{Number(order.yieldPercent || 0).toFixed(1)}<small>%</small></strong><p>PASS attempts ÷ all test attempts</p></article></section>
    <QuantitySourceNote order={order}/><section className="wo-visuals"><article className="wo-panel wo-result-summary"><div className="wo-panel-head"><div><h3>Local Result Summary</h3><p>Latest Local result of each unique serial number · independent of MES</p></div></div><div className="wo-result-body"><div className="wo-result-ring" style={{ '--pass': `${currentPassRate}%` }}><span><strong>{passingPieces.toLocaleString()}</strong><small>LOCAL PASS PCS</small></span></div><div className="wo-result-counts"><p className="pass"><i/><span>Local latest PASS<small>Unique serials received by this system</small></span><strong>{passingPieces.toLocaleString()}</strong></p><p className="recheck"><i/><span>Local latest FAIL<small>Not counted as Local output</small></span><strong>{failingPieces.toLocaleString()}</strong></p></div></div><div className="wo-repeat-tests"><span><small>REPEAT TESTS</small><strong>{repeatTests.toLocaleString()}</strong></span><p>Additional tests of serials already seen</p><b>{testAttempts.toLocaleString()} total tests</b></div><div className="wo-time"><span>Started <b>{formatDateTime(order.firstResultAt)}</b></span><span>Latest output <b>{formatDateTime(order.lastResultAt)}</b></span></div></article>
      <article className="wo-panel operation-panel"><div className="wo-panel-head"><div><h3>Local Shift Breakdown</h3><p>Local test attempts by production shift</p></div></div>{order.shifts.map(item => <div className="operation-row" key={item.shift}><span><b>{item.shift}</b><small>{item.attempts} attempts</small></span><i><b style={{ width: `${item.attempts ? item.passAttempts / item.attempts * 100 : 0}%` }}/></i><strong>{item.passAttempts} PASS</strong></div>)}</article>
      <article className="wo-panel operation-panel"><div className="wo-panel-head"><div><h3>Machines</h3><p>Local latest PASS per machine for this WO</p></div></div>{(order.machineDetails ?? order.machines.map(machineId => ({ machineId }))).map(machine => <div className="operation-row wo-machine-source" key={machine.machineId}><span><b>{machine.machineName || 'Unnamed machine'}</b><small>M/C ID: {machine.machineId}</small></span><div className="wo-machine-output" title="Unique serials whose latest result is PASS, attributed to this machine"><strong>{machine.output == null ? '—' : Number(machine.output).toLocaleString()} <small>pcs</small></strong><span>Local PASS output</span></div></div>)}</article>
    </section>
    <ProductionRecords order={order} results={results} loading={resultsLoading} error={resultsError} page={page} onPageChange={onPageChange} onOpenRecord={onOpenRecord} searchDraft={searchDraft} onSearchDraftChange={onSearchDraftChange} onSearch={onSearch} onClearSearch={onClearSearch} appliedSearch={appliedSearch} resultFilter={resultFilter} onResultFilterChange={onResultFilterChange} sortOrder={sortOrder} onSortOrderChange={onSortOrderChange}/>
  </div>
}

const processCards = [
  { key: 'balance', label: 'Active Balance', short: 'BALANCE', system: systems.balance },
  { key: 'magnet', label: 'Auto Insert Magnet Rubber', short: 'INSERT', system: systems.magnet },
]

function retentionLabel(order) {
  if (!order) return { label: 'No production data', note: 'This WO has not entered this process', kind: 'empty' }
  if (order.status === 'ARCHIVED') return { label: 'Archived', note: 'Detailed records available from MES Archive', kind: 'archived' }
  if (order.status === 'COMPLETED') return { label: 'Waiting retention', note: order.purgeAfter ? `Due ${formatDateTime(order.purgeAfter)}` : 'Retention date not scheduled', kind: 'completed' }
  return { label: 'Active', note: 'Retention has not started', kind: 'active' }
}

function WorkOrderOverview({ workOrder, balance, insert, loading, canClose, onSelect, onClose }) {
  const available = [balance, insert].filter(Boolean)
  const model = available[0]?.model
  const target = available[0]?.targetQty
  return <section className="wo-process-overview">
    <header className="wo-overview-head">
      <div><small>WORK ORDER OVERVIEW</small><h2>{workOrder}</h2><p>{model ? `Model ${model}` : 'Compare production progress across both processes'}</p></div>
      {target != null && <div><span>Shared target</span><strong>{Number(target).toLocaleString()} <small>pcs</small></strong></div>}
    </header>
    <div className="wo-process-grid">
      {processCards.map(card => {
        const order = card.key === 'balance' ? balance : insert
        const state = retentionLabel(order)
        const progress = Math.min(100, Math.max(0, Number(order?.progressPercent || 0)))
        return <article className={`wo-process-card ${card.key}`} key={card.key} style={{ '--process-accent': card.system.accent }}>
          <div className="wo-process-title"><span>{card.short}</span><div><h3>{card.label}</h3><p>{card.system.desc}</p></div></div>
          {loading && !order ? <div className="wo-process-loading">Loading process summary...</div> : order ? <>
            <div className="wo-process-output"><span><small>{workOrderQuantitySource(order).label}</small><strong>{Number(order.actualQty).toLocaleString()} <em>/ {Number(order.targetQty).toLocaleString()} pcs</em></strong></span><b>{progress.toFixed(1)}%</b></div>
            <QuantitySourceNote order={order}/><p className="wo-source-progress">{workOrderQuantitySource(order).progressLabel}</p><div className="wo-process-progress"><i style={{ width: `${progress}%` }}/></div>
            <div className="wo-process-stats"><span><small>Local latest PASS</small><strong>{Number(order.currentPassQty || 0).toLocaleString()}</strong></span><span><small>Local latest FAIL</small><strong>{Number(order.currentFailQty || 0).toLocaleString()}</strong></span><span><small>Last result</small><strong>{order.lastResultAt ? formatDateTime(order.lastResultAt) : '—'}</strong></span></div>
            <div className="wo-process-foot"><span className={`wo-process-status ${state.kind}`}><i/>{state.label}<small>{state.note}</small></span><div className="wo-process-actions">{canClose && order.status === 'ACTIVE' && <button className="close-process" onClick={() => onClose(card, order)}>Close process</button>}<button onClick={() => onSelect(card.key)}>View details <Icon name="chev" size={16}/></button></div></div>
          </> : <div className="wo-process-missing"><Icon name="machine" size={25}/><strong>{state.label}</strong><span>{state.note}</span></div>}
        </article>
      })}
    </div>
  </section>
}

function CloseProcessDialog({ target, workOrder, busy, error, onCancel, onConfirm }) {
  const [note, setNote] = useState('')
  if (!target) return null
  const submit = event => { event.preventDefault(); onConfirm(note.trim()) }
  return <div className="mes-modal-backdrop"><section className="mes-modal close-process-modal" role="dialog" aria-modal="true" aria-labelledby="close-process-title">
    <button className="mes-modal-close" onClick={onCancel} aria-label="Close">×</button>
    <small>MANUAL WORK ORDER COMPLETION</small><h3 id="close-process-title">Close {target.card.label}?</h3>
    <p>This closes only the <strong>{target.card.short}</strong> process for WO <strong>{workOrder}</strong>. Its 7-day retention countdown starts immediately; the other process is not changed.</p>
    <form onSubmit={submit}><label>Reason for manual closure<textarea autoFocus value={note} minLength={8} maxLength={1000} onChange={event => setNote(event.target.value)} placeholder="Explain why this process is being closed before reaching the target" required/></label>
      {error && <div className="mes-form-error">{error}</div>}<div className="mes-modal-actions"><button type="button" onClick={onCancel} disabled={busy}>Cancel</button><button className="danger" disabled={busy || note.trim().length < 8}>{busy ? 'Closing process...' : 'Confirm & start retention'}</button></div></form>
  </section></div>
}

export default function QueryWorkOrder({ system, systemKey, revisions, canCloseWorkOrderProcess = false }) {
  const isLive = true
  const {workOrder:selected,process:selectedProcess}=readWorkOrderRoute(window.location.search)
  const routeSystem=systemKey||(system.processType==='ACTIVE_BALANCE'?'balance':'magnet')
  const [query, setQuery] = usePageState('query', selected)
  const [page, setPage] = usePageState('page', 1)
  const [cursors, setCursors] = usePageState('cursors', [null])
  const [searchDraft, setSearchDraft] = usePageState('searchDraft', '')
  const [appliedSearch, setAppliedSearch] = usePageState('appliedSearch', '')
  const [resultFilter, setResultFilter] = usePageState('resultFilter', '')
  const [sortOrder, setSortOrder] = usePageState('sortOrder', 'newest')
  const [closeTarget, setCloseTarget] = useState(null)
  const [closeBusy, setCloseBusy] = useState(false)
  const [closeError, setCloseError] = useState('')
  const revision = revisions?.[selected] || 0
  const balanceSummary = useApiResource(options => isLive && selected ? rotorApi.workOrder(selected, systems.balance.processType, options) : Promise.resolve(null), [selected, isLive], revision)
  const insertSummary = useApiResource(options => isLive && selected ? rotorApi.workOrder(selected, systems.magnet.processType, options) : Promise.resolve(null), [selected, isLive], revision)
  const balanceOrder = balanceSummary.data?.workOrder === selected ? balanceSummary.data : null
  const insertOrder = insertSummary.data?.workOrder === selected ? insertSummary.data : null
  const selectedSystem = selectedProcess ? systems[selectedProcess] : null
  const currentOrder = selectedProcess === 'balance' ? balanceOrder : selectedProcess === 'magnet' ? insertOrder : null
  const summariesLoading = balanceSummary.loading || insertSummary.loading
  const summaryError = balanceSummary.error || insertSummary.error
  const results = useApiResource(async options => {
    if (!isLive || !selected || !currentOrder || !selectedSystem || currentOrder.status === 'ARCHIVED') return null
    const response = await rotorApi.workOrderResults(selected, { page: 1, cursor: cursors[page - 1], includeTotal: true, pageSize: PAGE_SIZE, search: appliedSearch || undefined, result: resultFilter || undefined, sort: sortOrder, processType: selectedSystem.processType }, options)
    return response ? { ...response, workOrder: selected, process: selectedProcess, requestedPage: page, appliedSearch, resultFilter, sortOrder } : null
  }, [isLive, selected, selectedProcess, page, cursors, currentOrder?.status, appliedSearch, resultFilter, sortOrder], revision)
  const currentResults = results.data?.workOrder === selected && results.data?.process === selectedProcess && results.data?.requestedPage === page && results.data?.appliedSearch === appliedSearch && results.data?.resultFilter === resultFilter && results.data?.sortOrder === sortOrder ? results.data : null
  const resetRecordFilters = () => { setSearchDraft(''); setAppliedSearch(''); setResultFilter(''); setPage(1); setCursors([null]) }
  const search = event => { event.preventDefault(); const value = query.trim(); if (value) { navigate(workOrderRoute(routeSystem,value)); resetRecordFilters() } }
  const searchRecords = event => { event.preventDefault(); setAppliedSearch(searchDraft.trim()); setPage(1); setCursors([null]) }
  const changeResultFilter = value => { setResultFilter(value); setPage(1); setCursors([null]) }
  const changeSortOrder = value => { setSortOrder(value); setPage(1); setCursors([null]) }
  const changeResultsPage = nextPage => {
    if (nextPage > page) {
      const nextCursor = currentResults?.nextCursor
      if (!nextCursor) return
      setCursors(current => [...current.slice(0, page), nextCursor])
    }
    setPage(nextPage)
  }
  const cancelClose = () => { if (!closeBusy) { setCloseTarget(null); setCloseError('') } }
  const confirmClose = async note => {
    if (!closeTarget || closeBusy) return
    setCloseBusy(true); setCloseError('')
    try {
      await rotorApi.completeWorkOrderProcess(selected, closeTarget.order.processType, closeTarget.order.operationCode, closeTarget.order.updatedAt, note)
      setCloseTarget(null)
      await Promise.all([balanceSummary.reload(), insertSummary.reload()])
    } catch (error) {
      setCloseError(error.message || 'Unable to close this process')
    } finally { setCloseBusy(false) }
  }

  return <>
    <div className="retention-title"><PageTitle system={selectedSystem || system} title={selectedProcess ? `${selectedProcess === 'balance' ? 'Balance' : 'Insert'} Work Order Details` : 'Query by Work Order'} sub={selectedProcess ? `Process-specific production details for WO ${selected}` : 'Search once to compare Balance and Insert production progress'} showActions={false} back={selectedProcess ? () => navigate(workOrderRoute(routeSystem,selected)) : undefined}/><button className="retention-open" onClick={() => navigate(`/${system.processType==='ACTIVE_BALANCE'?'balance':'magnet'}/retention`)}>WO Retention</button></div>
    <section className="wo-search-card"><form onSubmit={search}><label><Icon name="search" size={20}/><input value={query} onChange={event => setQuery(event.target.value)} placeholder="Enter Work Order"/></label><button type="submit">Search WO</button></form></section>
    {selected && !selectedProcess && (summariesLoading || balanceOrder || insertOrder) && (<WorkOrderOverview
      workOrder={selected} balance={balanceOrder} insert={insertOrder} loading={summariesLoading}
      canClose={canCloseWorkOrderProcess}
      onClose={(card, order) => { setCloseTarget({ card, order }); setCloseError('') }}
      onSelect={process => navigate(workOrderRoute(routeSystem,selected,process))}/>) }
    {selected && !summariesLoading && !balanceOrder && !insertOrder && <section className="wo-empty"><Icon name="search" size={30}/><h2>Work Order not found</h2><p>{summaryError || `No Balance or Insert data found for ${selected}`}</p></section>}
    {isLive && selectedProcess && currentOrder && (<LiveWorkOrderDashboard
      order={currentOrder} results={currentResults} resultsLoading={results.loading} resultsError={results.error}
      page={page} onPageChange={changeResultsPage}
      onOpenRecord={eventId => navigate(`/${selectedProcess}/record/${eventId}`)}
      searchDraft={searchDraft} onSearchDraftChange={setSearchDraft} onSearch={searchRecords}
      onClearSearch={resetRecordFilters} appliedSearch={appliedSearch} resultFilter={resultFilter}
      onResultFilterChange={changeResultFilter} sortOrder={sortOrder} onSortOrderChange={changeSortOrder}/>) }
    {selected && (balanceOrder || insertOrder) && (<MesArchivePanel workOrder={selected}/>) }
    <CloseProcessDialog target={closeTarget} workOrder={selected} busy={closeBusy} error={closeError} onCancel={cancelClose} onConfirm={confirmClose}/>
  </>
}
