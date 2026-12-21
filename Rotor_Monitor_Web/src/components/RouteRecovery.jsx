import WorkOrderLink from './WorkOrderLink.jsx'
import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { rotorApi } from '../api/rotorApi.js'
import './RouteRecovery.css'

export default function RouteRecovery({ item, onRefresh, onClose }) {
  const dialog = useRef(null)
  const submitted = useRef(false)
  const [preview, setPreview] = useState(null)
  const [index, setIndex] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [result, setResult] = useState(null)
  useEffect(() => {
    const modal = dialog.current
    modal.showModal()
    const controller = new AbortController()
    rotorApi.routeRecovery(item.resultId, { signal: controller.signal }).then(data => {
      if (controller.signal.aborted) return
      if (!data || data.updatedAt !== item.updatedAt) throw new Error('This failure changed. Close and refresh the list.')
      setPreview(data)
    }).catch(err => {
      if (!controller.signal.aborted) setError(err.message)
    })
    return () => {
      controller.abort()
      modal.close()
    }
  }, [item])

  const verify = preview?.mode === 'VERIFY'
  const queue = preview?.mode === 'QUEUE'
  const locked = preview?.mode === 'LOCKED'
  const canSelect = preview && !locked && (!verify || preview.stations.length > 0)
  async function submit(recheck) {
    if (submitted.current || (!recheck && !preview?.stations[index])) return
    submitted.current = true
    setBusy(true)
    try {
      const reply = recheck
        ? await rotorApi.recheckSerial(item.resultId, preview.updatedAt)
        : await rotorApi.recoverRoute(item.resultId, preview.stations[index], preview.updatedAt, queue)
      if (!reply) throw new Error('Could not confirm the trial. Check delivery history.')
      setResult(reply)
    } catch (err) {
      setError(err.message || 'Check delivery history before retrying.')
    } finally {
      setBusy(false)
      onRefresh()
    }
  }

  return createPortal(<dialog ref={dialog} className="route-recovery" aria-labelledby="recovery-title"
    onCancel={event => { event.preventDefault(); if (!busy) onClose() }}>
    <div className="recovery-head">
      <small>MES DELIVERY / MODEL PROFILE</small>
      <h2 id="recovery-title">{item.state === 'UNVERIFIED' ? 'Review Route' : 'Fix Route'} ? {preview?.model || <WorkOrderLink value={item.workOrder}/>}</h2>
      <button type="button" disabled={busy} onClick={onClose} aria-label="Close">×</button>
    </div>
    <dl>{[['Work order', <WorkOrderLink value={item.workOrder}/>], ['Serial number', item.serialNumber], ['Part number', item.partNo],
      ['Process', item.process.replaceAll('_', ' ')], ['Line', preview?.line], ['Result', item.result]].map(([label, value]) =>
      <div key={label}><dt>{label}</dt><dd>{value || '—'}</dd></div>)}</dl>
    {!result && <p className="recovery-note">{item.detail}</p>}
    {!preview && !error && <p role="status">Checking saved route and delivery status?</p>}
    {preview && !result && !error && <>
      {preview.lastGroup && <p><strong>Last destination</strong> ? {preview.lastGroup} / {preview.lastStation || '?'}
        {preview.httpStatus && ' ? HTTP ' + preview.httpStatus}</p>}
      {preview.lockedUntil && <p className="recovery-note">MES delivery is locked. Next hourly check ? {new Date(preview.lockedUntil).toLocaleString('en-GB', { timeZone: 'Asia/Bangkok' })} (Bangkok).</p>}
      {verify && <p className="recovery-note">Recheck compares serial history with group yield without sending. A confirmed match can release waiting pieces.</p>}
      {verify && preview.tried?.length > 0 && <p><strong>Previously attempted groups</strong> ? {preview.tried.join(', ')}</p>}
      {verify && preview.stationError && <p role="alert">{preview.stationError}</p>}
      {verify && canSelect && <p>Only untried groups are listed. A trial sends this serial to the selected group only if history, quota and yield checks allow it.</p>}
      {locked && <p>Refresh after the lock clears to try a new destination.</p>}
      <h3>Model profile route</h3>
      {preview.currentRoutes.length > 0 && <div className="recovery-current">
        <strong>Current destinations</strong>
        {preview.currentRoutes.map((route, i) => <div key={i}>
          {route.group} · {route.stationName || 'Station not set'}
          {route.routeCode && ' · Route ' + route.routeCode}
          {route.stepSequence != null && ' · Step ' + route.stepSequence}
        </div>)}
      </div>}
      {preview.draft && <p>Last trial · {preview.draft.group} / {preview.draft.station}</p>}
      {canSelect && (preview.stationError ? <p role="alert">{preview.stationError}</p> : preview.stations.length ? <label>Group / Section / Station
        <select value={index} disabled={busy} onChange={event => setIndex(event.target.value)}>
          <option value="">Select a destination from MES</option>
          {preview.stations.map((station, i) => <option key={station.group} value={i}>
            {station.group} / {station.section} / {station.station}
          </option>)}
        </select></label> : <p role="alert">No eligible stations. Check the MES line and group catalog.</p>)}
      {queue && <p>MES rejected the earlier attempts because the MO was not inline or was closed. Save the current station for this group and return this serial to the hourly queue. No immediate send.</p>}
      {canSelect && !verify && !queue && preview.stations.length > 0 && <p><strong>{preview.matching} matching record(s) including this trial.</strong> Only this serial number will be sent now.
        Once MES yield confirms an increase for the selected group, the profile will be updated and eligible records will return to the hourly queue.</p>}
    </>}
    {busy && <p role="status">Checking MES history. Please wait?</p>}
    {error && <p role="alert">{error}</p>}
    {result && <div role="status" className={result.state === 'SENT' ? 'recovery-ok' : 'recovery-note'}>
      <strong>{result.state.replaceAll('_', ' ')}</strong><p>{result.detail}</p>
      {!verify && result.state === 'SENT' && <strong>{result.queued} additional record(s) queued.</strong>}
      {result.state === 'VERIFYING_GROUP' && <p>Verification continues automatically. Do not resend.</p>}
    </div>}
    <div className="recovery-actions">
      <button disabled={busy} onClick={onClose}>{result || error ? 'Close' : 'Cancel'}</button>
      {!result && !error && verify &&
        <button type="button" className="route-fix" disabled={busy} onClick={() => submit(true)}>Recheck This Serial</button>}
      {!result && !error && canSelect && preview.stations.length > 0 &&
        <button type="button" className="route-fix" disabled={busy || index === ''} onClick={() => submit(false)}>
        {busy ? 'Processing?' : verify ? 'Try Selected Group' : queue ? 'Save & Queue 1 Record' : 'Save & Retry 1 Record'}</button>}
    </div>
  </dialog>, document.body)
}
