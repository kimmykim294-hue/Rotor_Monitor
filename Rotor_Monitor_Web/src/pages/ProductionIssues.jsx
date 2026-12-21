import WorkOrderLink from '../components/WorkOrderLink.jsx'
import { useEffect, useRef, useState } from 'react'
import { useVisiblePolling } from '../hooks/useVisiblePolling.js'
import { rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import { summarizeAlarmReason } from '../utils/machineStatus.js'
import { Icon } from '../components/Dashboard.jsx'
import './ProductionIssues.css'

const formatTime = value => value ? new Date(value).toLocaleString('en-GB', { timeZone: 'Asia/Bangkok', dateStyle: 'medium', timeStyle: 'short' }) : '—'
const statuses = { OPEN: 'Action required', ACKNOWLEDGED: 'Acknowledged', VERIFYING: 'Verifying', RESOLVED: 'Resolved' }
const categories = { WO_CLOSED_OR_FULL: 'Work order full / closed', LINE_LOCKED: 'Production line locked', ARCHIVED_LATE_RESULT: 'Result on archived work order' }
const reason = issue => summarizeAlarmReason(issue.lastFailureMessage || issue.lastFailureCode || categories[issue.category] || issue.category)
function Status({ value }) { return <span className={`pi-status ${value.toLowerCase()}`}><i/>{statuses[value] || value}</span> }

function IssueDetail({ issue, tick, refresh,systemKey }) {
  const [correctedWorkOrder, setCorrectedWorkOrder] = useState(issue.correctionWorkOrder || '')
  const [note, setNote] = useState('')
  const [saving, setSaving] = useState(false)
  const [actionError, setActionError] = useState('')
  const actions = useApiResource(options => rotorApi.issueActions(issue.id, options), [issue.id], tick)
  async function act(callback) {
    if (saving) return
    setSaving(true); setActionError('')
    try { await callback(); setNote(''); refresh() }
    catch (error) { setActionError(error.message || 'Unable to update this issue.') }
    finally { setSaving(false) }
  }
  return <article className="pi-detail" aria-label="Selected issue">
    <div className="pi-detail-heading"><div><span className="pi-eyebrow">INCIDENT #{issue.id}</span><h2>{issue.machineId}</h2><p>{categories[issue.category] || issue.category.replaceAll('_', ' ')}</p></div><Status value={issue.status}/></div>
    <div className="pi-reason"><Icon name="bell"/><div><strong>Reported reason</strong><p>{reason(issue)}</p></div></div>
    <div className="pi-evidence"><div><span>WORK ORDER</span><strong><WorkOrderLink value={issue.workOrder}/></strong></div><div><span>LATEST SERIAL</span><strong>{issue.lastSerialNumber || '—'}</strong></div><div><span>OCCURRENCES</span><strong>{issue.occurrenceCount}<small>{issue.reopenedCount || 0} reopened</small></strong></div></div>
    <dl className="pi-facts">{[['First detected', formatTime(issue.firstSeenAt)], ['Last detected', formatTime(issue.lastSeenAt)], ['Acknowledged by', issue.acknowledgedBy || 'Not acknowledged'], ['Corrected work order', issue.correctionWorkOrder || 'Not confirmed'], ['Verification started', formatTime(issue.verificationStartedAt)], ['Resolved by', issue.resolvedBy || '—']].map(([label, value]) => <div key={label}><dt>{label}</dt><dd>{value}</dd></div>)}</dl>
    <div className="pi-evidence-links"><button disabled={!issue.lastEventId} onClick={() => navigate(`/${systemKey}/record/${issue.lastEventId}`)}><Icon name="list" size={16}/>View failure record<Icon name="chev" size={14}/></button><button onClick={() => navigate(`/${systemKey}/machine/${encodeURIComponent(issue.machineId)}`)}><Icon name="machine" size={16}/>Open machine<Icon name="chev" size={14}/></button></div>
    {issue.resolutionNote && <div className="pi-resolution-note"><Icon name="check"/><div><strong>Resolution note</strong><p>{issue.resolutionNote}</p></div></div>}
    {issue.status === 'OPEN' && <div className="pi-acknowledge"><div><strong>Take ownership of this issue</strong><p>Acknowledge to let the team know it is being investigated. This does not resolve it.</p></div><button className="pi-primary" disabled={saving} onClick={() => act(() => rotorApi.acknowledgeIssue(issue.id, issue.lastSeenAt))}><Icon name="check" size={16}/>{saving ? 'Saving…' : 'Acknowledge'}</button></div>}
    {issue.status === 'VERIFYING' && <p className="pi-verifying"><Icon name="clock" size={18}/>A correction was detected. Waiting for verification before automatic resolution.</p>}
    {actionError && <div className="pi-error" role="alert">{actionError}</div>}
    {issue.status !== 'RESOLVED' && <details className="pi-manual"><summary><span><strong>Manual resolution</strong><small>Confirm the corrected WO and record your checks</small></span><Icon name="down" size={18}/></summary><form onSubmit={event => { event.preventDefault(); act(() => rotorApi.resolveIssue(issue.id, correctedWorkOrder.trim(), note.trim())) }}>
      <p>Only resolve after verifying the operator changed WO. Original failed records remain unchanged.</p>
      <label htmlFor="pi-corrected-wo">Corrected work order<input id="pi-corrected-wo" placeholder="Enter the new WO number" value={correctedWorkOrder} maxLength={100} onChange={event => setCorrectedWorkOrder(event.target.value)} disabled={saving} required/></label>
      <label htmlFor="pi-resolution-note">Verification notes<textarea id="pi-resolution-note" placeholder="Describe what you checked and the corrective action taken…" value={note} minLength={8} maxLength={1000} onChange={event => setNote(event.target.value)} disabled={saving} required/></label>
      <div className="pi-form-footer"><small>At least 8 characters · Saved to the audit trail</small><button className="pi-primary" disabled={saving || !correctedWorkOrder.trim() || correctedWorkOrder.trim() === issue.workOrder || note.trim().length < 8}>{saving ? 'Saving…' : 'Confirm resolution'}</button></div>
    </form></details>}
    <section className="pi-timeline"><div className="pi-section-title"><Icon name="clock" size={18}/><h3>Activity trail</h3><span>Latest 50 entries · Bangkok time</span></div>
      {actions.error ? <p className="pi-error" role="alert">{actions.error}</p> : actions.loading && !actions.data ? <p className="pi-muted">Loading activity…</p> : actions.data?.length ? <ol>{actions.data.map(action => <li key={action.id}><div><strong>{action.action.replaceAll('_', ' ')}</strong><time>{formatTime(action.at)}</time></div><span>{action.actor}{action.workOrder ? <> · WO <WorkOrderLink value={action.workOrder}/></> : ''}</span>{action.note && <p>{action.note}</p>}</li>)}</ol> : <p className="pi-muted">No activity recorded yet.</p>}
    </section>
  </article>
}

export default function ProductionIssues({ changes, processType='ACTIVE_BALANCE', systemKey='balance' }) {
  const [includeResolved, setIncludeResolved] = useState(false)
  const [page, setPage] = useState(1)
  const [cursors, setCursors] = useState([null])
  const [selectedId, setSelectedId] = useState(null)
  const [tick, setTick] = useState(0)
  useVisiblePolling(setTick)
  const resource = useApiResource(async options => {
    const result = await rotorApi.productionIssues(includeResolved, page, options, processType, cursors[page - 1])
    if (!Array.isArray(result?.items)) throw new Error('Issue records are unavailable. Please try again.')
    return { ...result, scope: `${includeResolved}:${page}` }
  }, [includeResolved, page, processType, cursors], tick)
  const previousChanges = useRef(changes)
  const reloadIssues = resource.reload
  useEffect(() => {
    if (previousChanges.current === changes) return
    previousChanges.current = changes
    if (changes?.issueChanged && document.visibilityState === 'visible') reloadIssues()
  }, [changes, reloadIssues])
  const current = resource.data?.scope === `${includeResolved}:${page}`
  const items = current ? resource.data?.items || [] : []
  const pending = resource.loading || (!current && !resource.error)
  const selected = items.find(item => item.id === selectedId) || items[0]
  const changeScope = value => { setIncludeResolved(value); setPage(1); setCursors([null]); setSelectedId(null) }
  const nextPage = () => {
    if (!resource.data?.nextCursor) return
    setCursors(current => { const copy = current.slice(0, page); copy[page] = resource.data.nextCursor; return copy })
    setPage(value => value + 1)
  }
  const refresh = () => setTick(value => value + 1)
  const empty = current && !resource.error && items.length === 0
  return <div className="pi-page">
    <div className="pi-heading"><div><span className="pi-eyebrow">PRODUCTION MONITOR / EXCEPTION MANAGEMENT</span><h1>Production Issues<span className="pi-heading-dot"/></h1><p>Find the cause. Confirm the correction. Keep production moving.</p></div><button className="pi-refresh" disabled={pending} onClick={refresh}><Icon name="clock" size={17}/>{pending ? 'Updating…' : 'Refresh'}</button></div>
    <div className="pi-guide"><span className="pi-guide-icon"><Icon name="bell" size={22}/></span><div><strong>Catch work order & line exceptions</strong><p>WO full, closed, or line locked — investigate here without changing the original production record.</p></div><span className="pi-guide-tag">TRACEABLE BY DESIGN</span></div>
    <div className="pi-toolbar"><div className="pi-tabs" role="group" aria-label="Issue scope"><button aria-pressed={!includeResolved} className={!includeResolved ? 'active' : ''} onClick={() => changeScope(false)}><Icon name="bell" size={16}/>Needs attention</button><button aria-pressed={includeResolved} className={includeResolved ? 'active' : ''} onClick={() => changeScope(true)}><Icon name="list" size={16}/>All issues & history</button></div><span className="pi-sync"><i className={pending ? 'busy' : resource.error ? 'failed' : ''}/>{pending ? 'Checking for updates' : resource.error ? 'Update unavailable' : 'Checks every 30s while visible'}</span></div>
    {resource.error && <div className="pi-error" role="alert"><Icon name="bell"/><div><strong>Unable to refresh issues</strong><p>{resource.error}</p></div><button onClick={refresh}>Try again</button></div>}
    {pending && !current && <div className="pi-loading" role="status"><Icon name="clock" size={28}/><h2>Loading production issues</h2><p>Retrieving the latest incident records…</p></div>}
    {empty && <section className="pi-empty" aria-label="No issues"><span className="pi-empty-kicker">{includeResolved ? 'ISSUE HISTORY' : page > 1 ? 'END OF RESULTS' : 'ATTENTION QUEUE'}</span><div className="pi-empty-symbol"><Icon name={includeResolved || page > 1 ? 'list' : 'check'} size={38}/><span/></div><h2>{page > 1 ? 'You’ve reached the end' : includeResolved ? 'No incidents recorded yet' : 'Nothing needs your attention'}</h2><p>{page > 1 ? 'There are no more issues on this page. Return to the previous page to continue reviewing.' : includeResolved ? 'Recorded incidents and their resolution history will appear here.' : 'No open work order or line-lock issues were found. New incidents will appear here as they are detected.'}</p><div className="pi-empty-actions">{page > 1 ? <button className="pi-primary" onClick={() => setPage(value => value - 1)}><Icon name="back" size={16}/>Previous page</button> : <button className="pi-primary" onClick={() => navigate(`/${systemKey}/overview`)}><Icon name="grid" size={16}/>Back to Overview</button>}{!includeResolved && <button className="pi-text-button" onClick={() => changeScope(true)}>View issue history<Icon name="chev" size={15}/></button>}</div><div className="pi-empty-note"><Icon name="link" size={14}/>This queue tracks WO / line exceptions, not all machine alarms.</div></section>}
    {items.length > 0 && <div className="pi-layout"><section className="pi-list" aria-label="Issue list"><div className="pi-list-heading"><div><h2>{includeResolved ? 'Incident history' : 'Attention queue'}</h2><p>Most recently detected first</p></div><span>{items.length} on this page</span></div><div className="pi-list-items">{items.map(issue => <button key={issue.id} type="button" aria-pressed={selected?.id === issue.id} className={`pi-item ${selected?.id === issue.id ? 'selected' : ''}`} onClick={() => setSelectedId(issue.id)}><div className="pi-item-top"><span className="pi-machine-icon"><Icon name="machine" size={19}/></span><strong>{issue.machineId}</strong><Status value={issue.status}/></div><span className="pi-item-wo">WO <b><WorkOrderLink value={issue.workOrder}/></b></span><span className="pi-item-reason">{reason(issue)}</span><span className="pi-item-foot"><span>{issue.occurrenceCount} occurrence{issue.occurrenceCount === 1 ? '' : 's'}</span><span>{formatTime(issue.lastSeenAt)}</span></span></button>)}</div><div className="pi-pager"><button aria-label="Previous page" disabled={page === 1 || pending} onClick={() => setPage(value => value - 1)}><Icon name="back" size={16}/></button><span>Page <strong>{page}</strong></span><button aria-label="Next page" disabled={!resource.data?.hasMore || pending} onClick={nextPage}><Icon name="chev" size={16}/></button></div></section><IssueDetail systemKey={systemKey} key={selected.id} issue={selected} tick={tick} refresh={refresh}/></div>}
    <section className="pi-workflow" aria-label="Issue handling workflow"><div className="pi-workflow-title"><span className="pi-eyebrow">RESPONSE WORKFLOW</span><h2>From detection to resolution</h2></div>{[['01', 'Investigate', 'Review the failure reason, machine and WO.'], ['02', 'Acknowledge', 'Mark it as being investigated — not resolved.'], ['03', 'Verify & resolve', 'Confirm the corrected WO and retain the audit trail.']].map(([number, title, description]) => <div className="pi-workflow-step" key={number}><span>{number}</span><div><strong>{title}</strong><p>{description}</p></div></div>)}</section>
  </div>
}
