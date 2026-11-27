import { formatDateTime } from '../api/rotorApi.js'
import './MesSyncStatus.css'

export default function MesSyncStatus({ source, syncedAt, group, failed, error, busy, disabled, message, onSync }) {
  const groupMismatch = error?.includes('MES has no unambiguous quantity for this WO and group')
  const feedback = groupMismatch
    ? 'Group may be incorrect — no matching Group found in MES.'
    : failed ? 'MES sync failed · showing last available quantity.' : message
  return <div className="mes-sync-status">
    <div className="mes-sync-row"><span className="mes-sync-time">{source} · {source === 'MES' ? `Synced ${syncedAt ? formatDateTime(syncedAt) : 'time unavailable'}` : 'MES quantity pending'}</span><button type="button" aria-label="Sync MES now" disabled={disabled || busy} onClick={onSync}><span aria-hidden="true">↻</span>{busy ? 'Syncing…' : 'Sync'}</button></div>
    {group && <span className="mes-sync-group">Group · {group}</span>}
    {(failed || message) && <span className={`mes-sync-feedback ${groupMismatch ? 'is-error' : failed ? 'is-warning' : ''}`} role="status">{feedback}</span>}
  </div>
}
