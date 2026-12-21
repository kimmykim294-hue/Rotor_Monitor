import WorkOrderLink from '../components/WorkOrderLink.jsx'
import { useState } from 'react'
import { usePageState } from '../hooks/usePageState.js'
import { Icon, LogTable, PageTitle } from '../components/Dashboard.jsx'
import { rotorApi, toLogRow } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import { DeliveryHistory } from '../components/PartDeliveries.jsx'

function utcPeriod(days) {
  const to = new Date()
  const plantNow = new Date(to.getTime() + 7 * 60 * 60 * 1000)
  const from = new Date(Date.UTC(plantNow.getUTCFullYear(), plantNow.getUTCMonth(), plantNow.getUTCDate() - (days - 1)) - 7 * 60 * 60 * 1000)
  return { from: from.toISOString(), to: to.toISOString() }
}

export default function MachineResultHistory({ machineId, system, systemKey, goBack, revision }) {
  const lockedWorkOrder = new URLSearchParams(window.location.search).get('workOrder')?.trim() ?? ''
  const [days, setDays] = usePageState('pages/MachineResultHistory.jsx:days', 1)
  const [page, setPage] = usePageState('pages/MachineResultHistory.jsx:page', 1)
  const [cursors, setCursors] = usePageState('pages/MachineResultHistory.jsx:cursors', [null])
  const [draftSearch, setDraftSearch] = usePageState('pages/MachineResultHistory.jsx:draftSearch', '')
  const [search, setSearch] = usePageState('pages/MachineResultHistory.jsx:search', '')
  const [exporting, setExporting] = useState(false)
  const [exportError, setExportError] = useState(null)
  const [delivery, setDelivery] = useState(null)
  const [retryError, setRetryError] = useState(null)
  const [retrying, setRetrying] = useState(false)
  const period = lockedWorkOrder ? null : utcPeriod(days)
  const resource = useApiResource(options => rotorApi.machineResults(machineId, {
    page: 1,
    cursor: cursors[page - 1],
    includeTotal: true,
    pageSize: 20,
    from: period?.from,
    to: period?.to,
    search,
    workOrder: lockedWorkOrder || undefined,
    processType: system.processType,
  }, options), [machineId, days, page, cursors[page - 1], search, lockedWorkOrder, system.processType], revision)
  const rows = (resource.data?.items || []).map(toLogRow)

  async function retryDelivery() {
    setRetryError(null)
    setRetrying(true)
    try {
      await rotorApi.retryDelivery(delivery.mesDeliveryId)
      setDelivery(null)
      resource.reload()
    } catch (error) {
      setRetryError(error.message)
    } finally {
      setRetrying(false)
    }
  }

  function changePeriod(value) {
    setDays(value)
    setPage(1)
    setCursors([null])
  }

  function submitSearch(event) {
    event.preventDefault()
    setSearch(draftSearch.trim())
    setPage(1)
    setCursors([null])
  }

  function nextPage() {
    if (!resource.data?.nextCursor) return
    setCursors(current => [...current.slice(0, page), resource.data.nextCursor])
    setPage(value => value + 1)
  }

  async function exportExcel() {
    if (!lockedWorkOrder || exporting) return
    setExporting(true)
    setExportError(null)
    try {
      const file = await rotorApi.exportMachineResults(machineId, {
        workOrder: lockedWorkOrder,
        processType: system.processType,
      })
      const match = file.disposition?.match(/filename\*?=(?:UTF-8''|")?([^";]+)/i)
      const fileName = match ? decodeURIComponent(match[1].replace(/"$/, '')) : `${machineId}_${lockedWorkOrder}_results.xlsx`
      const url = URL.createObjectURL(file.blob)
      const link = document.createElement('a')
      link.href = url
      link.download = fileName
      document.body.appendChild(link)
      link.click()
      link.remove()
      URL.revokeObjectURL(url)
    } catch (error) {
      setExportError(error.message)
    } finally {
      setExporting(false)
    }
  }

  return <>
    <PageTitle system={system} title="Machine Traceability Log"
      sub={<>{machineId} · {lockedWorkOrder ? <>WO <WorkOrderLink value={lockedWorkOrder}/></> : 'Production result history'}</>}
      back={goBack} showActions={false}/>
    {lockedWorkOrder ? <section className="overview-period machine-period"><div><strong>Work order scope</strong>
      <p>Showing retained results from this machine for WO <WorkOrderLink value={lockedWorkOrder}/> only.</p></div></section>
      : <section className="overview-period machine-period"><div><strong>Result period</strong><p>{period.from.slice(0, 10)} — {period.to.slice(0, 10)}</p></div><div role="group" aria-label="Result history period">{[[1, 'Today'], [7, 'Last 7 days'], [30, 'Last 30 days']].map(([value, label]) => <button key={value} aria-pressed={days === value} onClick={() => changePeriod(value)}>{label}</button>)}</div></section>}
    <section className="panel full-log machine-result-history">
      <form className="log-toolbar" onSubmit={submitSearch}><label><Icon name="search" size={17}/><input value={draftSearch} onChange={event => setDraftSearch(event.target.value)} placeholder={lockedWorkOrder ? 'Search serial number in this WO...' : 'Search serial number or work order...'}/></label><button type="submit">Search</button>{search && <button type="button" onClick={() => { setDraftSearch(''); setSearch(''); setPage(1); setCursors([null]) }}>Clear</button>}{lockedWorkOrder && <button className="export-excel-button" type="button" disabled={exporting} onClick={exportExcel}><Icon name="download" size={16}/>{exporting ? 'Exporting…' : 'Export Excel'}</button>}</form>
      {exportError && <div className="api-inline-error">Could not export results. {exportError}</div>}
      {resource.error && <div className="api-inline-error">{resource.error}</div>}
      {delivery && <DeliveryHistory key={delivery.mesDeliveryId} row={delivery}
        close={() => { setDelivery(null); setRetryError(null) }}
        retry={['WAITING_PROFILE', 'WO_FULL', 'NEEDS_REVIEW'].includes(delivery.mesStatus) && delivery.output !== 'TEST FAIL' ? retryDelivery : null}
        retrying={retrying} retryError={retryError}/>}
      {resource.loading ? <div className="api-loading">Loading traceability history...</div> : rows.length ? <LogTable rows={rows} showPartNo detailed showOpCycleTime showMesStatus onOpenMesStatus={row => { setDelivery(row); setRetryError(null) }} onOpenRecord={eventId => navigate(`/${systemKey}/record/${eventId}`)}/> : <div className="api-loading">{lockedWorkOrder ? <>No retained results found for WO <WorkOrderLink value={lockedWorkOrder}/> on this machine</> : 'No results found for this period'}</div>}
      <div className="api-pagination"><span aria-live="polite">{resource.loading ? 'Loading records…' : `Showing ${rows.length ? (page - 1) * 20 + 1 : 0}–${rows.length ? (page - 1) * 20 + rows.length : 0}${resource.data?.total != null ? ` of ${resource.data.total.toLocaleString()}` : ''} records`}</span><span>Page <b>{page}</b>{resource.data?.totalPages != null && <> of <b>{Math.max(1, resource.data.totalPages)}</b></>}</span><button disabled={resource.loading || page <= 1} onClick={() => setPage(value => value - 1)}>Previous</button><button disabled={resource.loading || !resource.data?.hasMore} onClick={nextPage}>Next</button></div>
    </section>
  </>
}
