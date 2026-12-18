import { useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import { Icon } from '../components/Dashboard.jsx'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import './MachineSettings.css'

function SettingsValue({ value }) {
  if (Array.isArray(value)) {
    if (!value.length) return '[]'
    return <ol className="settings-list">{value.map((item, index) =>
      <li key={index}><SettingsValue value={item}/></li>)}</ol>
  }
  if (value === null || typeof value !== 'object') return value === '' ? '""' : String(value)
  const entries = Object.entries(value)
  if (!entries.length) return '{}'
  return <dl className="settings-data">{entries.map(([key, item]) =>
    <div key={key}>
      <dt>{key}</dt>
      <dd>{/password|secret|token|api[_-]?key/i.test(key) ? '••••••••' : <SettingsValue value={item}/>}</dd>
    </div>)}</dl>
}

function SettingsEditor({ initial }) {
  const [version, setVersion] = useState(initial)
  const [draft, setDraft] = useState(null)
  const [busy, setBusy] = useState(false)
  const [needsReload, setNeedsReload] = useState(false)
  const [message, setMessage] = useState(null)
  const editing = draft !== null
  const original = JSON.stringify(version.settings ?? {}, null, 2)
  const dirty = editing && draft !== original

  async function reload(save = false) {
    if (busy) return
    if (!save && dirty && !window.confirm('Discard edits and load the latest settings?')) return
    setBusy(true)
    setMessage(null)
    let saved = false
    try {
      if (save) {
        // Preserve duplicate keys for server-side validation.
        await rotorApi.saveMachineSettings(draft, version.etag)
        saved = true
      }
      setVersion(await rotorApi.machineSettings())
      setDraft(null)
      setNeedsReload(false)
      if (saved) setMessage({ text: 'Settings saved.' })
    } catch (error) {
      if (saved || error.status === 412) setNeedsReload(true)
      setMessage({ error: true, text: saved
        ? 'Settings were saved. Reload to get the latest version.'
        : error.status === 412
          ? 'Another version was published. Copy your edits before reloading.'
          : error.message })
    } finally {
      setBusy(false)
    }
  }

  function save() {
    if (!dirty || busy || needsReload) return
    try {
      const value = JSON.parse(draft)
      if (!value || typeof value !== 'object' || Array.isArray(value)) {
        throw new Error('Settings must be a JSON object enclosed in { }.')
      }
    } catch (error) {
      setMessage({ error: true, text: error.message })
      return
    }
    return reload(true)
  }

  return <section className="machine-settings-panel" aria-busy={busy}>
    <div className="machine-settings-actions">
      <strong>{version.etag ? `Version ${version.etag.replaceAll('"', '')}` : 'Not yet published'}</strong>
      {(!editing || needsReload) && <button disabled={busy} onClick={() => reload()}>Reload</button>}
      {editing ? <>
        <button disabled={busy} onClick={() => {
          setDraft(null)
          if (!needsReload) setMessage(null)
        }}>Cancel</button>
        <button className="primary" disabled={busy || needsReload || !dirty} onClick={save}>
          {busy ? 'Working…' : 'Save'}
        </button>
      </> : <button className="primary" disabled={busy || needsReload} onClick={() => {
        setMessage(null)
        setDraft(original)
      }}>Edit</button>}
    </div>
    {message && <p role={message.error ? 'alert' : 'status'}>{message.text}</p>}
    {editing ? <label className="settings-editor">
      Settings JSON · Passwords are visible. Saving updates all machines.
      <textarea autoFocus spellCheck={false} autoComplete="off" autoCapitalize="off"
        value={draft} readOnly={busy || needsReload} onChange={event => {
          setDraft(event.target.value)
          setMessage(null)
        }}/>
    </label> : version.settings === null
      ? <p>No settings published. Choose Edit to paste the first JSON configuration.</p>
      : <SettingsValue value={version.settings}/>}
  </section>
}

function SettingsContent() {
  const resource = useApiResource(rotorApi.machineSettings)
  if (resource.loading) return <p role="status">Loading machine settings…</p>
  if (resource.error) return <div role="alert">{resource.error} <button onClick={resource.reload}>Retry</button></div>
  return <SettingsEditor initial={resource.data}/>
}

export default function MachineSettings({ canManageSettings }) {
  return <section className="machine-settings-page">
    <div className="machine-settings-header">
      <button type="button" onClick={() => navigate('/system-jobs')}><Icon name="back" size={16}/>System Jobs</button>
      <h1><Icon name="settings" size={26}/>Machine Settings</h1>
      <p>One configuration shared by all machines.</p>
    </div>
    {canManageSettings ? <SettingsContent/> : <p role="status">Admin access is required to edit machine settings.</p>}
  </section>
}
