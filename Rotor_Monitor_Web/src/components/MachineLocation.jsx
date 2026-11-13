import { useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'

export default function MachineLocation({ machineId, location, onSaved }) {
  const permissions = useApiResource(options => rotorApi.me(options), [])
  const [editing, setEditing] = useState(false)
  const [draft, setDraft] = useState('')
  const [saving, setSaving] = useState(false)
  const [error, setError] = useState('')
  const canEdit = permissions.data?.canEditMachineLocation === true
  async function save(event) {
    event.preventDefault()
    setSaving(true)
    setError('')
    try {
      const result = await rotorApi.updateMachineLocation(machineId, draft)
      onSaved(result.location)
      setEditing(false)
    } catch (err) { setError(err.message || 'Unable to save location') }
    finally { setSaving(false) }
  }
  return <section className="machine-location" aria-label="Machine location">
    <div><strong>Machine location</strong><p>{location || 'Not specified'}</p></div>
    {canEdit && !editing && <button onClick={() => { setDraft(location || ''); setError(''); setEditing(true) }}>Edit location</button>}
    {canEdit && editing && <form onSubmit={save}>
      <label htmlFor="machine-location-input">Location</label>
      <input id="machine-location-input" value={draft} onChange={event => setDraft(event.target.value)} maxLength={300} disabled={saving} placeholder="e.g. Building A, Floor 1, Line 3" autoFocus/>
      <div><button type="submit" disabled={saving}>{saving ? 'Saving…' : 'Save'}</button><button type="button" disabled={saving} onClick={() => setEditing(false)}>Cancel</button></div>
      <small>Up to 300 characters. Leave blank to clear.</small>
      {error && <p role="alert">{error}</p>}
    </form>}
  </section>
}
