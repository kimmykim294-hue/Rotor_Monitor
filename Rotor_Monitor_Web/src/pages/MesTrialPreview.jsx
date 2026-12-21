import WorkOrderLink from '../components/WorkOrderLink.jsx'
import { useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'

const rowKey = row => JSON.stringify([row.line, row.section, row.group, row.station])

export default function MesTrialPreview({ workOrder, processType, confirmRoute }) {
  const [open, setOpen] = useState(false)
  const [resultId, setResultId] = useState('')
  const [stations, setStations] = useState([])
  const [attempts, setAttempts] = useState({})
  const [results, setResults] = useState([])
  const [rows, setRows] = useState([])
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const sample = results.find(item => String(item.id) === resultId)
  const selected = rows.filter(row => stations.includes(rowKey(row)))
  const attempt = attempts[resultId]
  const locked = Boolean(attempt && !attempt.outcome.canRetry)
  const updateAttempt = changes => setAttempts(current => ({
    ...current, [resultId]: { ...current[resultId], ...changes },
  }))
  const load = async action => {
    setBusy(true)
    setError('')
    try { await action() }
    catch (reason) { setError(reason.message) }
    finally { setBusy(false) }
  }
  const toggle = () => {
    setOpen(!open)
    if (!open) load(async () => setResults(await rotorApi.mesTrialResults({ workOrder, processType })))
  }
  const selectResult = id => {
    setResultId(id)
    setRows([])
    setStations(attempts[id]?.rows.map(rowKey) ?? [])
    if (id) load(async () => {
      const all = await rotorApi.mesTrialStations(id)
      const seen = new Set()
      const available = all.filter(row => {
        const group = row.group.toUpperCase()
        if (seen.has(group)) return false
        seen.add(group)
        return true
      })
      setRows(available)
      if (!attempts[id] && available.length === 1) setStations([rowKey(available[0])])
    })
  }
  const checkHistory = () => load(async () => {
    const result = await rotorApi.discoverModelProfile(workOrder, sample.processType)
    const groups = new Set(attempt.rows.map(row => row.group.toUpperCase()))
    const routes = (result.allRoutes ?? result.routes ?? []).filter(route => {
      const group = route.groupName.toUpperCase()
      return route.recognized && groups.delete(group)
    })
    updateAttempt({ history: { result, routes } })
  })
  const send = () => load(async () => {
    const outcome = await rotorApi.sendMesTrial(resultId, selected)
    updateAttempt({ outcome, rows: selected, history: null })
  })

  return <section className="mp-trial" aria-label="MES trial preview">
    <button type="button" className="mp-check-mes" aria-expanded={open} disabled={busy}
      onClick={toggle}>{open ? 'Hide trial preview' : 'Preview single-piece trial'}</button>
    {open && <>
      <p>Try one group at a time using its first station. The first successful response is checked against WO history before it is counted.</p>
      {busy && <p role="status">Loading…</p>}
      {error && <p role="alert">{error}</p>}
      {!busy && !error && results.length === 0 && <p>No production results found for this WO.</p>}
      <label>Production result <select value={resultId} disabled={busy} onChange={event => selectResult(event.target.value)}>
        <option value="">Select a result</option>
        {results.map(item => <option key={item.id} value={item.id}>{item.barcode} · {item.lineName || 'No line'} · {item.result} · #{item.id}</option>)}
      </select></label>
      {sample && <>
        {rows.some(row => row.group.toUpperCase() === 'ROTOR_BALANCE') && /^ROTOR\s+ASSY\s*\([FR]\)/i.test(sample.partName || '') &&
          <VerifiedHistory key={workOrder} workOrder={workOrder} busy={busy} load={load}/>}
        <fieldset>
          <legend>Filtered line info</legend>
          {!busy && !error && rows.length === 0 && <p>No stations match the result process and Catalog.</p>}
          {rows.map(row => <label key={rowKey(row)} className="mp-trial-row">
            <input type="checkbox" checked={stations.includes(rowKey(row))}
              disabled={locked || busy} onChange={event => {
                const key = rowKey(row)
                const checked = event.target.checked
                setStations(current => checked ? [...current, key] : current.filter(value => value !== key))
              }}/>
            {row.line} / {row.section} / {row.group} / {row.station}
          </label>)}
        </fieldset>
        {selected.length > 0 && <div>
          <p><strong>Review</strong> · WO <WorkOrderLink value={workOrder}/> · {sample.barcode} · {sample.result} · {selected.length} station(s)</p>
          <ul>{selected.map(row => <li key={rowKey(row)}>{row.line} / {row.section} / {row.group} / {row.station}</li>)}</ul>
        </div>}
        <div className="mp-trial-actions">
          <button type="button" className="mp-check-mes" disabled={!selected.length || locked || busy}
            onClick={send}>{attempt?.outcome.canRetry ? 'Retry send to MES' : 'Confirm send to MES'}</button>
        </div>
      </>}
      {attempt && <div aria-live="polite">
        {attempt.outcome.canRetry && <p>WO is full. MES did not record this result. You can retry when the WO can accept results.</p>}
        <p><strong>MES response</strong> · {attempt.outcome.status == null ? 'Delivery unverified' : `HTTP ${attempt.outcome.status}`}</p>
        <pre>{attempt.outcome.body}</pre>
        <p><strong>Delivery status</strong> · {attempt.outcome.state?.replaceAll('_', ' ') || 'Needs review'}</p>
        {attempt.outcome.detail && <p>{attempt.outcome.detail}</p>}
        {attempt.history && <p>{attempt.history.routes.length
          ? `Found in MES history: ${attempt.history.routes.map(route => route.groupName).join(', ')}.`
          : 'No selected groups found in MES history.'}</p>}
        <div className="mp-trial-actions">
          <button type="button" className="mp-check-mes" disabled={busy} onClick={checkHistory}>Check MES</button>
          {attempt.history?.routes.map(route => <button key={route.groupName} type="button" className="mp-confirm-route"
            disabled={busy} onClick={() => load(() => confirmRoute(attempt.history.result, route))}>Confirm {route.groupName}</button>)}
        </div>
      </div>}
    </>}
  </section>
}

export function VerifiedHistory({ workOrder, busy, load }) {
  const [saved, setSaved] = useState(false)
  const [history, setHistory] = useState(null)
  const submit = event => {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    const codes = name => String(data.get(name)).split(/\r?\n/).map(value => value.trim()).filter(Boolean)
    load(async () => {
      const front = codes('front')
      const rear = codes('rear')
      const entered = new Set([...front, ...rear].map(code => code.toUpperCase()))
      if (history?.unresolved.some(code => !entered.has(code.toUpperCase()))) {
        throw new Error('Assign each unresolved MES barcode to its verified side before saving.')
      }
      await rotorApi.initializeRotorHistory({
        workOrder, frontPartNo: data.get('frontPart').trim(), rearPartNo: data.get('rearPart').trim(),
        frontBarcodes: front, rearBarcodes: rear,
      })
      setSaved(true)
    })
  }
  return <details><summary>Set verified starting history for shared Twin group</summary>
    {saved ? <p>Verified history saved for WO <WorkOrderLink value={workOrder}/>.</p> : <form key={JSON.stringify(history)} onSubmit={submit}>
      <button type="button" disabled={busy} onClick={() => load(async () => setHistory(await rotorApi.rotorHistory(workOrder)))}>Read F/R history from MES</button>
      {history && <p>Front {history.front.length} · Rear {history.rear.length}</p>}
      {history?.unresolved.length > 0 && <p role="alert">Verify the side for these barcodes: {history.unresolved.join(', ')}</p>}
      {['front', 'rear'].map(side => <fieldset key={side}><legend>{side === 'front' ? 'Front (F)' : 'Rear (R)'}</legend>
        <label>Part No <input name={side + 'Part'} defaultValue={history?.[side + 'Part'] ?? ''} required /></label>
        <label>Barcodes accepted by MES (one per line)<textarea name={side} defaultValue={history?.[side].join('\n') ?? ''}/></label>
      </fieldset>)}
      <label><input type="checkbox" required/> I verified both lists against the complete MES history for WO <WorkOrderLink value={workOrder}/>. An empty list means zero accepted pieces.</label>
      <button disabled={busy}>Save starting history</button>
    </form>}
  </details>
}
