import { useState } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import JobsPagination from './JobsPagination.jsx'
const emptyPage = { page: 1, pageSize: 10, totalItems: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false }

export default function DatabaseMonitor({ onClose }) {
  const [page, setPage] = useState(1)
  const [pageSize, setPageSize] = useState(10)
  const [sort, setSort] = useState('size')
  const [refresh, setRefresh] = useState(0)
  const resource = useApiResource(options => rotorApi.databaseStorage({ page, pageSize, sort }, options), [page, pageSize, sort], refresh)
  const data = resource.data
  const database = data?.database
  return <section className="jobs-panel database-monitor">
    <div className="jobs-panel-head"><div><h2>Database monitor</h2><p>Storage estimates are read from PostgreSQL statistics without scanning every table.</p></div><div className="database-actions"><button onClick={() => setRefresh(value => value + 1)}>Refresh</button><button className="planning-close" onClick={onClose}>Close</button></div></div>
    {resource.error ? <div className="database-error">{resource.error}</div> : !database ? <div className="database-loading">Loading database statistics...</div> : <>
      <div className="database-summary">
        <article><span>Database size</span><strong>{database.displaySize}</strong><small>{database.name}</small></article>
        <article><span>Estimated rows</span><strong>{database.estimatedRows.toLocaleString()}</strong><small>{database.tableCount} tables</small></article>
        <article><span>Table / index</span><strong>{database.tableSize}</strong><small>Indexes {database.indexSize}</small></article>
        <article><span>Growth</span><strong>{data.growth.display24Hours ?? 'Collecting'}</strong><small>24h · 7d {data.growth.display7Days ?? 'collecting'}</small></article>
      </div>
      <div className="database-toolbar"><p>Rows and dead rows are PostgreSQL estimates and may change after ANALYZE.</p><label>Sort by<select value={sort} onChange={event => { setPage(1); setSort(event.target.value) }}><option value="size">Largest size</option><option value="rows">Most rows</option><option value="dead-rows">Most dead rows</option><option value="name">Table name</option></select></label></div>
      <div className="jobs-table database-table"><table><thead><tr><th>TABLE</th><th>EST. ROWS</th><th>DEAD ROWS</th><th>TABLE DATA</th><th>INDEXES</th><th>TOTAL SIZE</th><th>LAST AUTOVACUUM</th></tr></thead><tbody>{(data.tables || []).map(table => <tr key={table.name}><td className="database-table-name">{table.name}</td><td>{table.estimatedRows.toLocaleString()}</td><td className={table.estimatedDeadRows > 0 ? 'database-dead' : ''}>{table.estimatedDeadRows.toLocaleString()}</td><td>{table.tableSize}</td><td>{table.indexSize}</td><td><strong>{table.totalSize}</strong></td><td>{formatDateTime(table.lastAutovacuumAt)}</td></tr>)}</tbody></table></div>
      <JobsPagination value={data.pagination || emptyPage} setPage={setPage} setPageSize={value => { setPage(1); setPageSize(value) }}/>
    </>}
  </section>
}

