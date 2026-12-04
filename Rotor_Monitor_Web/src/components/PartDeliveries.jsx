import { useEffect, useRef } from 'react'
import './DeliveryHistory.css'

import { rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'

export default function PartDeliveries({workOrder,processType}) {



  const {data,error,reload} = useApiResource(options=>rotorApi.deliveries(workOrder,null,options),[workOrder])
  const parts = (data?.parts ?? []).filter(part => !processType || part.processType === processType)
  const partNos = [...new Set(parts.map(part => part.partNo?.trim()).filter(Boolean))].sort()
  const plans = useApiResource(options => partNos.length
    ? rotorApi.partTargets(workOrder, partNos, options)
    : Promise.resolve({}), [workOrder, partNos])
  return <section className="panel mp-list"><header className="mp-list-head"><h2>Part production</h2>
    <button onClick={() => { reload(); plans.reload() }}>Refresh</button></header>
    {error && <p role="alert">{String(error)}</p>}
    {plans.error && <p role="status">Could not load part targets. {String(plans.error)}</p>}
    <div className="mp-table-wrap"><table><thead><tr><th>Process</th><th>Part No</th><th>Received</th><th>Part target</th></tr></thead>
      <tbody>{parts.map(p=><tr key={JSON.stringify([p.processType,p.partNo])}><td>{p.processType}</td><td>{p.partNo || 'Unknown'}</td>
        <td>{p.received}</td><td>{plans.data?.[p.partNo?.trim()] ?? (plans.loading ? 'Loading…' : 'Unavailable')}</td></tr>)}</tbody></table></div>
  </section>
}

export function DeliveryHistory({ row, close, retry, retrying, retryError }) {
  const dialog = useRef(null)
  const { data, error, loading } = useApiResource(
    options => rotorApi.deliveryHistory(row.mesDeliveryId, options), [row.mesDeliveryId])
  useEffect(() => {
    const element = dialog.current
    element.showModal()
    return () => element.close()
  }, [])
  const label = state => state?.replaceAll('_', ' ').toLowerCase()
  const time = new Intl.DateTimeFormat('en-GB', {
    dateStyle: 'medium', timeStyle: 'medium', timeZone: 'Asia/Bangkok',
  })
  return <dialog ref={dialog} className="delivery-dialog" aria-labelledby="delivery-title"
    onCancel={event => { event.preventDefault(); close() }}>
    <header>
      <div><h2 id="delivery-title">MES delivery history</h2><p>{row.serial} · WO {row.work}</p></div>
      <button type="button" aria-label="Close delivery history" onClick={close}>×</button>
    </header>
    <div className="delivery-dialog-body">
      <section className="delivery-current" aria-label="Current MES status">
        <strong>{label(row.mesStatus)}</strong>
        {row.mesDetail && <p>{row.mesDetail}</p>}
      </section>
      {loading && <p role="status">Loading history…</p>}
      {error && <p role="alert">{error}</p>}
      {!loading && !error && !data?.length && <p>No delivery history recorded.</p>}
      {!!data?.length && <ol className="delivery-events">
        {data.map((entry, index) => <li key={index}>
          <div><strong>{label(entry.state)}</strong><time dateTime={entry.changedAt}>{time.format(new Date(entry.changedAt))}</time></div>
          <small>{entry.attempt ? `Attempt ${entry.attempt}` : 'Initial status'}</small>
          {entry.detail && <p>{entry.detail}</p>}
          {entry.destination && <details><summary>Destination</summary><pre>{entry.destination}</pre></details>}
        </li>)}
      </ol>}
    </div>
    <footer>
      {retryError && <p role="alert">{retryError}</p>}
      <button type="button" onClick={close}>Close</button>
      {retry && <button type="button" className="delivery-retry" disabled={retrying} onClick={retry}>
        {retrying ? 'Queueing…' : 'Queue for retry'}
      </button>}
    </footer>
  </dialog>
}
