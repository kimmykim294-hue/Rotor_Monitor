import { usePageState } from '../hooks/usePageState.js'
import { rotorApi, formatDateTime } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { Icon } from './Dashboard.jsx'
import './WorkOrderRetention.css'

function retentionState(item, now) {
  if (item.status === 'ACTIVE') return { kind: 'active', label: 'Active', note: 'Production in progress' }
  if (item.status === 'ARCHIVED' && item.detailRetentionStartedAt && !item.detailRetentionCompletedAt) return { kind: 'waiting', label: 'Archiving', note: 'Removing detailed results in batches' }
  if (item.status === 'ARCHIVED') return { kind: 'done', label: 'Completed', note: 'Summary available' }
  if (!item.purgeAfter) return { kind: 'waiting', label: 'Waiting', note: 'Date not scheduled' }
  if (Date.parse(item.purgeAfter) <= Date.parse(now)) return { kind: 'due', label: 'Due now', note: 'Awaiting next retention run' }
  return { kind: 'waiting', label: 'Scheduled', note: 'Waiting for retention' }
}

export default function WorkOrderRetention({ onSelect,processType }) {
  const [status, setStatus] = usePageState('components/WorkOrderRetention.jsx:status', 'ALL')
  const [page, setPage] = usePageState('components/WorkOrderRetention.jsx:page', 1)
  const [input, setInput] = usePageState('components/WorkOrderRetention.jsx:input', '')
  const [search, setSearch] = usePageState('components/WorkOrderRetention.jsx:search', '')
  const resource = useApiResource(options => rotorApi.workOrderRetention({ status, page, search,processType }, options), [status, page, search,processType])
  const { data, loading, error } = resource
  const current = data?.page || 1
  const pages = data?.totalPages || 1
  const start = Math.max(1, Math.min(current - 2, pages - 4))
  const visiblePages = Array.from({ length: Math.min(5, pages) }, (_, index) => start + index)
  const filters = [
    { value: 'ALL', label: 'All work orders', count: data ? data.active + data.waiting + data.archived : null, icon: 'list' },
    { value: 'ACTIVE', label: 'Active production', count: data?.active, icon: 'machine' },
    { value: 'WAITING', label: 'Waiting for retention', count: data?.waiting, icon: 'clock' },
    { value: 'ARCHIVED', label: 'Retention completed', count: data?.archived, icon: 'check' },
  ]
  const retentionDateLabel = status === 'ARCHIVED' ? 'Retention completed' : status === 'WAITING' ? 'Retention due' : 'Retention date'
  return <div className="retention-view" aria-busy={loading}>
    <div className="retention-overview" role="group" aria-label="Filter retention status">
      {filters.map(filter => <button key={filter.value} className={`retention-summary ${filter.value.toLowerCase()}`} aria-pressed={status === filter.value} onClick={() => { setStatus(filter.value); setPage(1) }}>
        <span className="retention-summary-icon"><Icon name={filter.icon} size={22}/></span>
        <span><span className="retention-summary-label">{filter.label}</span><strong>{filter.count == null ? '—' : filter.count.toLocaleString()}</strong></span>
        <span className="retention-selection" aria-hidden="true">{status === filter.value ? '●' : '○'}</span>
      </button>)}
    </div>
    <section className="panel retention-directory">
      <div className="retention-toolbar"><div><h2>{filters.find(filter => filter.value === status).label}</h2><p>{search ? `Results for “${search}”` : 'Track work orders through the retention process'}</p></div>
        <form onSubmit={event => { event.preventDefault(); setSearch(input.trim()); setPage(1) }}>
          <label className="retention-search"><Icon name="search" size={18}/><input aria-label="Work order number" placeholder="Search work order..." value={input} maxLength={100} onChange={event => setInput(event.target.value)}/></label>
          <button className="retention-search-submit" disabled={loading}>Search</button>
          <button type="button" className="retention-refresh" disabled={loading} onClick={() => resource.reload()} aria-label="Refresh retention list"><Icon name="clock" size={17}/> Refresh</button>
        </form>
      </div>
      {error && <div className="retention-error" role="alert">{error} <button onClick={() => resource.reload()} disabled={loading}>Retry</button></div>}
      <div className="retention-list-meta"><span>{data ? `${data.total.toLocaleString()} work orders${search ? ' matching search' : ''}` : 'Work orders'}</span><span role="status">{loading ? 'Updating…' : 'Dates shown in Thailand time'}</span></div>
      <div className="table-wrap retention-table-wrap"><table className="retention-table"><thead><tr><th>Work order / Model</th><th>Actual / Target</th><th>WO completed</th><th>{retentionDateLabel}</th><th>Status</th><th><span className="retention-sr-only">Open work order</span></th></tr></thead><tbody>
        {data?.items.map(item => { const state = retentionState(item, data.serverTime); const processLabel = item.processType === 'ACTIVE_BALANCE' ? 'Balance' : item.processType === 'AUTO_INSERT_MAGNET_RUBBER' ? 'Insert' : item.processType; return <tr key={`${item.workOrder}:${item.processType}:${item.operationCode}`}>
          <td><button className="retention-wo-link" onClick={() => onSelect(item.workOrder)}>{item.workOrder}</button><small>{item.model || 'No model supplied'} · {processLabel}</small></td>
          <td><strong>{item.actualQty == null ? '—' : item.actualQty.toLocaleString()}</strong><span className="retention-muted"> / {item.targetQty.toLocaleString()}</span><small>{item.actualQty == null ? 'MES pending' : 'MES · pcs'}</small></td>
          <td>{item.completedAt ? formatDateTime(item.completedAt) : '—'}</td><td>{(item.status === 'ARCHIVED' ? item.detailRetentionCompletedAt : item.purgeAfter) ? formatDateTime(item.status === 'ARCHIVED' ? item.detailRetentionCompletedAt : item.purgeAfter) : '—'}</td>
          <td><span className={`retention-badge ${state.kind}`}><i/>{state.label}</span><small>{state.note}</small></td>
          <td><button className="retention-open-row" onClick={() => onSelect(item.workOrder)} aria-label={`Open work order ${item.workOrder}`}><Icon name="chev" size={18}/></button></td>
        </tr> })}
        {!data?.items.length && <tr><td colSpan={6}><div className="retention-empty"><Icon name={loading ? 'clock' : 'search'} size={28}/><strong>{loading ? 'Loading work orders…' : error ? 'Unable to load work orders' : 'No work orders found'}</strong><span>{!loading && !error && 'Try a different status or work order number.'}</span>{search && !loading && <button onClick={() => { setInput(''); setSearch(''); setPage(1) }}>Clear search</button>}</div></td></tr>}
      </tbody></table></div>
      <nav className="retention-pagination" aria-label="Work order retention pages"><span>{data?.total ? `${(current - 1) * data.pageSize + 1}–${Math.min(current * data.pageSize, data.total)} of ${data.total} work orders` : '0 work orders'}<small>20 per page</small></span><div>
        <button disabled={loading || current <= 1} onClick={() => setPage(current - 1)}>Previous</button>
        {start > 1 && <><button disabled={loading} onClick={() => setPage(1)}>1</button><span>…</span></>}
        {visiblePages.map(number => <button key={number} className="retention-page-number" aria-label={`Page ${number}`} aria-current={current === number ? 'page' : undefined} disabled={loading} onClick={() => setPage(number)}>{number}</button>)}
        {start + visiblePages.length - 1 < pages && <><span>…</span><button disabled={loading} onClick={() => setPage(pages)}>{pages}</button></>}
        <button disabled={loading || current >= pages} onClick={() => setPage(current + 1)}>Next</button>
      </div></nav>
    </section>
    <div className="retention-explanation"><Icon name="clock" size={18}/><p>Detailed results are retained for 90 days after WO completion. Summaries remain until one year after completion. Active production and unresolved issues can delay cleanup.</p></div>
  </div>
}
