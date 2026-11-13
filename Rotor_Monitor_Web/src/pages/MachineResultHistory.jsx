import { useState } from 'react'
import { Icon, LogTable, PageTitle } from '../components/Dashboard.jsx'
import { rotorApi, toLogRow } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'

function utcPeriod(days) {
  const to = new Date()
  const plantNow = new Date(to.getTime() + 7 * 60 * 60 * 1000)
  const from = new Date(Date.UTC(plantNow.getUTCFullYear(), plantNow.getUTCMonth(), plantNow.getUTCDate() - (days - 1)) - 7 * 60 * 60 * 1000)
  return { from: from.toISOString(), to: to.toISOString() }
}

export default function MachineResultHistory({ machineId, system, systemKey, goBack, revision }) {
  const [days, setDays] = useState(1)
  const [page, setPage] = useState(1)
  const [cursors, setCursors] = useState([null])
  const [draftSearch, setDraftSearch] = useState('')
  const [search, setSearch] = useState('')
  const period = utcPeriod(days)
  const resource = useApiResource(options => rotorApi.machineResults(machineId, {
    page: 1,
    cursor: cursors[page - 1],
    includeTotal: false,
    pageSize: 20,
    from: period.from,
    to: period.to,
    search,
    processType: system.processType,
  }, options), [machineId, days, page, cursors[page - 1], search, system.processType], revision)
  const rows = (resource.data?.items || []).map(toLogRow)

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

  return <>
    <PageTitle system={system} title="Machine Traceability Log" sub={`${machineId} · Production result history`} back={goBack} showActions={false}/>
    <section className="overview-period machine-period"><div><strong>Result period</strong><p>{period.from.slice(0, 10)} — {period.to.slice(0, 10)}</p></div><div role="group" aria-label="Result history period">{[[1, 'Today'], [7, 'Last 7 days'], [30, 'Last 30 days']].map(([value, label]) => <button key={value} aria-pressed={days === value} onClick={() => changePeriod(value)}>{label}</button>)}</div></section>
    <section className="panel full-log machine-result-history">
      <form className="log-toolbar" onSubmit={submitSearch}><label><Icon name="search" size={17}/><input value={draftSearch} onChange={event => setDraftSearch(event.target.value)} placeholder="Search serial number or work order..."/></label><button type="submit">Search</button>{search && <button type="button" onClick={() => { setDraftSearch(''); setSearch(''); setPage(1); setCursors([null]) }}>Clear</button>}</form>
      {resource.error && <div className="api-inline-error">{resource.error}</div>}
      {resource.loading ? <div className="api-loading">Loading traceability history...</div> : rows.length ? <LogTable rows={rows} detailed onOpenRecord={eventId => navigate(`/${systemKey}/record/${eventId}`)}/> : <div className="api-loading">No results found for this period</div>}
      <div className="api-pagination"><span aria-live="polite">{resource.loading ? 'Loading records…' : `Showing ${rows.length ? (page - 1) * 20 + 1 : 0}–${rows.length ? (page - 1) * 20 + rows.length : 0} records`}</span><span>Page <b>{page}</b></span><button disabled={resource.loading || page <= 1} onClick={() => setPage(value => value - 1)}>Previous</button><button disabled={resource.loading || !resource.data?.hasMore} onClick={nextPage}>Next</button></div>
    </section>
  </>
}
