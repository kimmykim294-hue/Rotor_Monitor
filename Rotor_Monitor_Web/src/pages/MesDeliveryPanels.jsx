import TraceLink from '../components/TraceLink.jsx'
import { useState, useEffect } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import WorkOrderLink from '../components/WorkOrderLink.jsx'
import RouteRecovery from '../components/RouteRecovery.jsx'
import JobsPagination from './JobsPagination.jsx'
const emptyPage = { page: 1, pageSize: 10, totalItems: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false }

export function MesDeliveryQueue({ refresh, onClose, canClear, onRefresh }) {
  const [busy, setBusy] = useState(false)
  const [notice, setNotice] = useState('')
  const clearItem = async item => {
    if (busy || !window.confirm('Clear WO ' + item.workOrder + ' / ' + item.serialNumber +
      ' (' + processLabel(item.process) + ') from the MES queue?\nThis permanently stops retries for this result only. Production history is kept.')) return
    setBusy(true)
    try {
      const saved = await rotorApi.cancelMesDelivery(item.resultId, item.updatedAt)
      if (saved?.resultId !== item.resultId) throw new Error('Cancellation was not confirmed. Check the refreshed queue.')
      setNotice('Cleared ' + item.serialNumber + ' from the MES queue.')
    } catch (error) {
      setNotice(error.message || 'Could not confirm cancellation. Check the refreshed queue.')
    } finally {
      setBusy(false)
      onRefresh()
    }
  }
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [newestFirst, setNewestFirst] = useState(false)
  const { data, error } = useApiResource(options => rotorApi.mesDeliveryQueue({ page, pageSize, newestFirst }, options),
    [page, pageSize, newestFirst], refresh)
  return <section className="jobs-panel mes-failures-panel jobs-queue-panel">
    <div className="jobs-panel-head">
      <div><h2>MES delivery queue</h2><p>{newestFirst ? 'Newest first' : 'Oldest first'} &middot; Updates every 30 seconds</p></div>
      <div className="database-actions"><button type="button" onClick={onClose}>Close</button></div>
    </div>
    {error ? <div className="database-error">{error}</div> : !data ?
      <div className="database-loading">Loading MES queue...</div> : <>
        {notice && <p role="status" className="sj-foot">{notice}</p>}
        <MesDeliveryTable data={data} pending newestFirst={newestFirst}
          onSort={() => { setPage(1); setNewestFirst(value => !value) }} onClear={canClear ? clearItem : undefined} disabled={busy}/>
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

function MesDeliveryTable({ data, pending = false, newestFirst, onSort, onClear, hiddenView, onToggle, onFix, disabled }) {
  return <div className="jobs-table mes-failures-table"><table><thead><tr>{pending ?
    <th scope="col" aria-sort={newestFirst ? 'descending' : 'ascending'}>
      <button type="button" className="sj-sort" onClick={onSort} title={newestFirst ? 'Show oldest first' : 'Show newest first'}>
        RECEIVED <span aria-hidden="true">{newestFirst ? '\u2193' : '\u2191'}</span>
      </button>
    </th> : <th>UPDATED</th>}<th>WORK ORDER</th><th>SERIAL / PART</th><th>PROCESS</th><th>RESULT</th><th>STATUS</th><th>ATTEMPTS</th><th>DETAIL</th>{(!pending || onClear) && <th>ACTIONS</th>}</tr></thead><tbody>{data.items.length === 0 ? <tr><td className="mes-empty" colSpan={pending && !onClear ? 8 : 9}>{pending ? 'No pending MES deliveries.' : hiddenView ? 'No hidden failures.' : 'No visible failures.'}</td></tr> : data.items.map(item => <tr key={item.resultId}><td>{formatDateTime(pending ? item.receivedAt : item.updatedAt)}</td><td><strong><WorkOrderLink value={item.workOrder}/></strong><TraceLink wo={item.workOrder} part={item.partNo} process={item.process}/></td><td><strong>{item.serialNumber}</strong><small>{item.partNo}</small></td><td>{processLabel(item.process)}</td><td>{item.result}</td><td><span className={`mes-failure-state ${item.state.toLowerCase()}`}>{pending ? item.state.replaceAll('_', ' ') : failureStateLabel(item.state)}</span></td><td>{item.attempts}</td><td className="job-detail">{deliveryDetail(item)}</td>
        {pending && onClear && <td>
          {['QUEUED','WAITING_PROFILE','WAITING_MES_UNLOCK','LINE_LOCKED','WO_PAUSED','WO_NOT_OPEN'].includes(item.state)
            ? <button type="button" className="failure-view-action" disabled={disabled}
                aria-label={'Clear ' + item.serialNumber + ' from queue'} onClick={() => onClear(item)}>Clear</button>
            : <small>In progress</small>}
        </td>}
        {!pending && <td>
          {!hiddenView && (item.canFixRoute || item.state === 'UNVERIFIED') && <button type="button" className="route-fix" disabled={disabled}
            onClick={() => onFix(item)}>{item.state === 'UNVERIFIED' ? 'Review Route' : 'Fix Route'}</button>}
          <button type="button" className="failure-view-action" disabled={disabled}
          onClick={() => onToggle(item)}>{hiddenView ? 'Restore' : 'Hide'}</button></td>}
      </tr>)}</tbody></table></div>
}

export function MesDeliveryFailures({ onClose, refresh, onRefresh }) {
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
        setProgress(<>WO <WorkOrderLink value={order}/> · {index + 1} of {orders.length}</>)
        try {
          const result = await rotorApi.recheckMesDeliveries(order)
          if (!result) throw new Error('Recheck endpoint unavailable.')
          for (const key of ['total', 'confirmed', 'queued', 'held', 'skipped']) totals[key] += result[key]
          totals.errors.push(...result.errors)
          if (result.reasons?.length) totals.reasons.push(<>WO <WorkOrderLink value={order}/>: {result.reasons.join(" | ")}</>)
        } catch (error) {
          if ([401, 403].includes(error.status)) throw error
          totals.errors.push(<>WO <WorkOrderLink value={order}/>: {error.message}. Refresh to check its status.</>)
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
      {summary.errors.map((message,index) => <div className="mes-api-error" key={index}>{message}</div>)}
      {summary.reasons.length > 0 && <details><summary>Review reasons by work order</summary>
        {summary.reasons.map((reason,index) => <div key={index}>{reason}</div>)}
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

