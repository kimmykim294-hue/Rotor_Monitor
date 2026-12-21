import TraceLink from '../components/TraceLink.jsx'
import WorkOrderLink from './WorkOrderLink.jsx'
import { useEffect, useRef } from 'react'
import './DeliveryHistory.css'

import { rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'

export function DeliveryHistory({ row, close, retry, retrying, retryError }) {
  const dialog = useRef(null)
  const { data, error, loading } = useApiResource(
    options => rotorApi.deliveryHistory(row.mesDeliveryId, options), [row.mesDeliveryId])
  const planResource = useApiResource(
    options => rotorApi.deliveryPlan(row.mesDeliveryId, options), [row.mesDeliveryId])
  useEffect(() => {
    const element = dialog.current
    element.showModal()
    return () => element.close()
  }, [])
  const label = state => state?.replaceAll('_', ' ').toLowerCase()
  const current = data?.[0]
  const time = new Intl.DateTimeFormat('en-GB', {
    dateStyle: 'medium', timeStyle: 'medium', timeZone: 'Asia/Bangkok',
  })
  return <dialog ref={dialog} className="delivery-dialog" aria-labelledby="delivery-title"
    onCancel={event => { event.preventDefault(); close() }}>
    <header>
      <div><h2 id="delivery-title">MES delivery history</h2><p>{row.serial} · WO <WorkOrderLink value={row.work}/> <TraceLink wo={row.work} part={row.partNo}/></p></div>
      <button type="button" aria-label="Close delivery history" onClick={close}>×</button>
    </header>
    <div className="delivery-dialog-body">
      <section className="delivery-current" aria-label="Current MES status">
        {row.mesLock && current?.state !== 'SENT' ? <>
          <strong>Waiting for MES unlock &middot; Auto retry enabled</strong>
          <p>{row.mesDetail}</p>
          <p>WO locked {time.format(new Date(row.mesLock.lockedAt))} &middot; Lock responses {row.mesLock.retryCount}</p>
          <p>Last attempt {time.format(new Date(row.mesLock.lastAttemptAt))} &middot; Next retry {time.format(new Date(row.mesLock.nextRetryAt))}</p>
        </> : <>
          <strong>{label(current?.state ?? row.mesStatus)}</strong>
          {(current?.detail ?? row.mesDetail) && <p>{current?.detail ?? row.mesDetail}</p>}
        </>}
      </section>
      {planResource.error && <p role="alert">Could not load the WO delivery plan: {String(planResource.error)}</p>}
      {planResource.data?.plan && <section className="delivery-plan" aria-label="Work order delivery plan">
        <h3>WO delivery plan</h3>
        <p>Part {planResource.data.plan.part} · Line {planResource.data.plan.line}</p>
        <p>Part target <strong>{planResource.data.plan.partTarget.toLocaleString()}</strong> · WO target <strong>{planResource.data.plan.woTarget.toLocaleString()}</strong></p>
        <small>{planResource.data.plan.partTarget > planResource.data.plan.woTarget
          ? 'Groups are filled in sequence, up to the WO target per group. The final group receives the remainder.'
          : 'One destination per part. Shared Twin groups also follow the F/R quota.'}</small>
        <ol className="delivery-plan-routes">{planResource.data.routes.map(route => <li key={route.group}>
          <div><strong>{route.group}</strong><span>{route.rejected ? 'Not confirmed' : route.verified ? 'Confirmed for this WO' : 'Awaiting first-send verification'}</span></div>
          <small>{route.section} / {route.station}</small>
          <p>{route.sent.toLocaleString()} sent · {route.reserved.toLocaleString()} reserved / awaiting verification</p>
        </li>)}</ol>
      </section>}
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
