import { useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import { Icon } from '../components/Dashboard.jsx'
import { useApiResource } from '../hooks/useApiResource.js'
import { navigate } from '../useRoute.js'
import './MachineSettings.css'

const accountFields = [
  ['username', 'Username'], ['password', 'Password'], ['empid', 'Employee ID'],
  ['CLOSEPassword', 'CLOSE password'], ['NGPassword', 'NG password'],
]
const permissionFields = [['Role_PERMISSION', 'Role permissions'], ['Admin_PERMISSION', 'Admin permissions']]
const apiGroups = [
  ['AUTH_API', 'Authentication', ['login', 'mes-login']],
  ['WORKORDER_YIELD_API', 'Work Order Yield', [
    're-sync-workorder', 'get-sn-info', 'workorder-detail', 'get-mo-pass-yield', 'get-test-data', 'get-clob-test-data',
  ]],
  ['MES_ROUTING_API', 'MES Routing', ['line-info', 'routing-check', 'routing-update', 'no-route', 'trace-sn']],
  ['RESULT_MONITORING_API', 'Result Monitoring', ['production-results', 'heartbeat']],
]

function newSettings() {
  return {
    ...Object.fromEntries(accountFields.map(([key]) => [key, ''])),
    ...Object.fromEntries(permissionFields.map(([key]) => [key, []])),
    ...Object.fromEntries(apiGroups.map(([key, , routes]) => [
      key, { BaseURL: '', Endpoints: Object.fromEntries(routes.map(route => [route, ''])) },
    ])),
  }
}

function SettingsEditor({ initial }) {
  const [etag, setEtag] = useState(initial.etag)
  const [settings, setSettings] = useState(() => initial.settings ?? newSettings())
  const [ids, setIds] = useState(() => Object.fromEntries(permissionFields.map(([key]) =>
    [key, (initial.settings?.[key] ?? []).join('\n')])))
  const [dirty, setDirty] = useState(!initial.etag)
  const [busy, setBusy] = useState(false)
  const [needsReload, setNeedsReload] = useState(false)
  const [message, setMessage] = useState(null)
  const [reveal, setReveal] = useState(false)
  const [activeApi, setActiveApi] = useState(apiGroups[0][0])

  function changeSettings(update) {
    setSettings(update)
    setDirty(true)
    if (!needsReload) setMessage(null)
  }

  function applyVersion(version) {
    setSettings(version.settings ?? newSettings())
    setIds(Object.fromEntries(permissionFields.map(([key]) => [key, (version.settings?.[key] ?? []).join('\n')])))
    setEtag(version.etag)
    setDirty(!version.etag)
    setNeedsReload(false)
  }

  async function reload() {
    setBusy(true)
    setMessage(null)
    try {
      applyVersion(await rotorApi.machineSettings())
    } catch (error) {
      setMessage({ error: true, text: error.message })
    } finally {
      setBusy(false)
    }
  }

  async function save(event) {
    event.preventDefault()
    if (busy || needsReload || !dirty) return
    setBusy(true)
    setMessage(null)
    let saved = false
    try {
      const permissions = Object.fromEntries(permissionFields.map(([key]) =>
        [key, ids[key].split(/\r?\n/).map(id => id.trim()).filter(Boolean)]))
      await rotorApi.saveMachineSettings({ ...settings, ...permissions }, etag)
      saved = true
      applyVersion(await rotorApi.machineSettings())
      setMessage({ text: 'Settings published.' })
    } catch (error) {
      if (saved || error.status === 412) setNeedsReload(true)
      setMessage({ error: true, text: saved
        ? 'Settings were published. Reload to get the latest version.'
        : error.status === 412
          ? 'Another version was published. Your edits are still here. Reload the latest version before editing again.'
          : error.message })
    } finally {
      setBusy(false)
    }
  }

  const selected = settings[activeApi]
  return <form className="machine-settings-form" onSubmit={save} noValidate aria-busy={busy}>
    <fieldset disabled={busy} className="machine-settings-section">
      <legend>Account and permissions</legend>
      <div className="machine-settings-fields">
        {accountFields.map(([key, title]) => <label key={key}>{title}
          <input type={key.toLowerCase().includes('password') && !reveal ? 'password' : 'text'}
            autoComplete="off" value={settings[key]} onChange={event => {
              const value = event.target.value
              changeSettings(current => ({ ...current, [key]: value }))
            }}/>
        </label>)}
      </div>
      <label className="machine-settings-reveal"><input type="checkbox" checked={reveal}
        onChange={event => setReveal(event.target.checked)}/> Show password fields</label>
      <div className="machine-settings-fields">
        {permissionFields.map(([key, title]) => <label key={key}>{title}
          <textarea rows={3} value={ids[key]} placeholder="One employee ID per line"
            onChange={event => {
              setIds({ ...ids, [key]: event.target.value })
              setDirty(true)
              if (!needsReload) setMessage(null)
            }}/>
        </label>)}
      </div>
    </fieldset>
    <fieldset disabled={busy} className="machine-settings-section">
      <legend>API connections</legend>
      <div className="machine-settings-groups" role="group" aria-label="API connection">
        {apiGroups.map(([key, title]) => <button type="button" key={key} aria-pressed={key === activeApi}
          onClick={() => setActiveApi(key)}>{title}</button>)}
      </div>
      <label className="machine-settings-base">Base URL
        <input type="url" value={selected.BaseURL} placeholder="https://service.example/"
          onChange={event => {
            const value = event.target.value
            changeSettings(current => ({ ...current, [activeApi]: { ...current[activeApi], BaseURL: value } }))
          }}/>
      </label>
      <div className="machine-settings-fields">
        {Object.entries(selected.Endpoints).map(([key, path]) => <label key={key}>{key}
          <input value={path} onChange={event => {
            const value = event.target.value
            changeSettings(current => ({ ...current, [activeApi]: {
              ...current[activeApi], Endpoints: { ...current[activeApi].Endpoints, [key]: value },
            } }))
          }}/>
        </label>)}
      </div>
    </fieldset>
    <footer className="machine-settings-actions">
      <div>
        <strong>{etag ? `Version ${etag.replaceAll('"', '')}` : 'Not yet published'}</strong>
        {message && <p role={message.error ? 'alert' : 'status'} className={message.error ? 'is-error' : ''}>{message.text}</p>}
      </div>
      <button type="button" disabled={busy} onClick={reload}>{dirty ? 'Discard edits and reload' : 'Reload'}</button>
      <button type="submit" disabled={busy || needsReload || !dirty}>{busy ? 'Working…' : 'Publish settings'}</button>
    </footer>
  </form>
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
