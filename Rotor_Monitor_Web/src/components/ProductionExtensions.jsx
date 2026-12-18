import { useState } from 'react'
import { formatDateTime, rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import './ProductionExtensions.css'

function formatExtra(qty) {
  if (qty == null) return '\u2014'
  return qty > 0 ? '+' + qty.toLocaleString() : '0'
}

function requestId() {
  const bytes = crypto.getRandomValues(new Uint8Array(16))
  bytes[6] = (bytes[6] & 15) | 64
  bytes[8] = (bytes[8] & 63) | 128
  return Array.from(bytes, (b, i) => ([4,6,8,10].includes(i) ? '-' : '') + b.toString(16).padStart(2,'0')).join('')
}

function Approval({ scope, eligible, onSynced }) {
  const { data, loading, error, reload } = useApiResource(
    options => rotorApi.extensionHistory(scope, options), [scope.workOrder, scope.processType, scope.partNo])
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState('')
  const [approved, setApproved] = useState(false)
  const [id] = useState(requestId)
  async function submit(event) {
    event.preventDefault()
    if (busy || approved) return
    const form = new FormData(event.currentTarget)
    const additionalQty = Number(form.get('quantity'))
    const reason = String(form.get('reason')).trim()
    if (!reason || !Number.isSafeInteger(additionalQty) || additionalQty < 1) return
    setBusy(true)
    try {
      const result = await rotorApi.approveExtension({ ...scope, requestId: id, additionalQty, reason })
      setApproved(true)
      setMessage('Approved. New limit ' + result.allowedQty.toLocaleString() + ' PASS.')
      reload()
      onSynced()
    } catch (e) { setMessage(e.message) }
    finally { setBusy(false) }
  }
  return <>
    {loading && <p>Loading approvals...</p>}
    {error && <p role="alert">{error}</p>}
    {data?.length === 0 && <p>No quantity increases yet.</p>}
    {data?.length > 0 && <ol className="quantity-history" aria-label="Quantity increases, newest first">
      {data.map(item => <li key={item.extensionNo}>
        <div className="quantity-change">
          <b>+{item.additionalQty.toLocaleString()} pcs</b>
          <span>Production limit <b>{(item.allowedQty - item.additionalQty).toLocaleString()} &rarr; {item.allowedQty.toLocaleString()} pcs</b></span>
        </div>
        <div className="quantity-actor">
          <span><b>{item.approvedByType === 'MACHINE' ? 'Machine' : 'Admin'}</b> {item.approvedBy}</span>
          <time dateTime={item.approvedAt}>{formatDateTime(item.approvedAt)}</time>
        </div>
        {item.reason?.trim() && <div className="quantity-reason"><b>Reason</b> {item.reason}</div>}
      </li>)}
    </ol>}
    {eligible && !approved && data?.length > 0 && <form onSubmit={submit}>
      <label>Additional PASS<input name="quantity" required min="1" step="1" type="number"/></label>
      <label>Reason<input name="reason" required maxLength="500"/></label>
      <button disabled={busy}>Approve extension</button>
    </form>}
    {message && <p role="status">{message}</p>}
  </>
}

export function ExtensionSummary({ part, workOrder, processType, canApprove, onSynced }) {
  const [expanded, setExpanded] = useState(false)
  const limit = part.target + part.additionalQty
  const remaining = Math.max(0, limit - part.pass)
  const archived = part.status === 'ARCHIVED'
  const over = Math.max(0, part.pass - part.target)
  return <section className="extension-summary">
    {workOrder ? <>
      <strong>Production quantity (pcs)</strong>
      <div className="extension-counts">
        <span>Original target<b>{part.target.toLocaleString()}</b></span>
        <span>Machine extra<b>{formatExtra(part.machineExtraQty)}</b></span>
        <span>Admin extra<b>{formatExtra(part.adminExtraQty)}</b></span>
        <span>Production limit<b>{limit.toLocaleString()}</b></span>
        <span className="extension-pass">Total PASS<b>{part.pass.toLocaleString()}</b></span>
        <span className={over ? 'extra-production' : undefined}>Over Target<b>{over > 0 && '+'}{over.toLocaleString()}</b></span>
        <span>Remaining<b>{remaining.toLocaleString()}</b></span>
      </div>
      <div className="extension-meter" aria-hidden="true">
        <i style={{width: Math.min(part.pass, part.target) * 100 / limit + '%'}}/>
        <i style={{width: over * 100 / limit + '%'}}/>
      </div>
      <div className="quantity-key">
        <span>Within target {Math.min(part.pass, part.target).toLocaleString()}</span>
        <span>Over target {over.toLocaleString()}</span>
        <span>Remaining {remaining.toLocaleString()}</span>
      </div>
    </> : <>
    <strong>{part.partNo} &middot; {remaining ? 'Additional production' : 'Allocation reached'}</strong>
    <div>Target {part.target.toLocaleString()} + {part.additionalQty.toLocaleString()} approved
      <b> &middot; Allowed {limit.toLocaleString()} &middot; Remaining {remaining.toLocaleString()}</b></div>
    {!archived && <><div>Normal PASS {part.pass - part.extraPass} &middot; Overproduction PASS {part.extraPass}</div>
      <div className="extension-meter" aria-hidden="true"><i style={{width: (part.pass - part.extraPass) * 100 / limit + '%'}}/>
        <i style={{width: part.extraPass * 100 / limit + '%'}}/></div></>}
    </>}
    {canApprove && <><button className="quantity-toggle" type="button" aria-expanded={expanded} onClick={() => setExpanded(!expanded)}>
      <span>Quantity history ({part.extensionCount}){!remaining && !archived && ' / Approve more'}</span>
      <span>{expanded ? 'Hide' : 'Show'} <span aria-hidden="true">{expanded ? '\u2303' : '\u2304'}</span></span>
    </button>
      {expanded && <Approval key={part.extensionCount} scope={{workOrder, processType, partNo: part.partNo}}
        eligible={!remaining && !archived} onSynced={onSynced}/>}</>}
  </section>
}
