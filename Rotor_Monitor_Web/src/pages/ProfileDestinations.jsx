import { useState } from 'react'
import './ProfileDestinations.css'
import { rotorApi } from '../api/rotorApi.js'
import { VerifiedHistory } from './MesTrialPreview.jsx'

function isTwinRotor(name) {
  const text = name?.trim() ?? ''
  const match = /^ROTOR\s+ASSY\b\s*(?:\(\s*([FR])\s*\)|(?!\())/i.exec(text)
  if (!match) return false
  const prefix = match[1]?.toUpperCase()
  const suffix = /\(\s*([FR])\s*\)\s*$/i.exec(text)?.[1]?.toUpperCase()
  return Boolean((prefix || suffix) && (!prefix || !suffix || prefix === suffix))
}

export default function ProfileDestinations({ profile, onSaved, close }) {
  const [wo, setWo] = useState(profile.sourceWorkOrder || '')
  const [parts, setParts] = useState(null)
  const [part, setPart] = useState(null)
  const [rows, setRows] = useState([])
  const [choice, setChoice] = useState('')
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)
  const load = async fn => {
    setBusy(true)
    setMessage('')
    try { await fn() } catch (e) { setMessage(e.message) } finally { setBusy(false) }
  }
  const save = async (item, station) => {
    const updated = await rotorApi.savePartStation(profile.id, item.id, station)
    onSaved(updated)
    setMessage(`Saved ${item.partNo} → ${station.section} / ${station.group} / ${station.station}`)
  }
  const resolve = item => load(async () => {
    setPart(item)
    setChoice('')
    setRows([])
    const available = await rotorApi.profileStationOptions(item.id)
    const groups = profile.routes.map(row => row.groupName)
    const preferred = available.filter(row => groups.includes(row.group))
    const twin = profile.processType === 'ACTIVE_BALANCE' && isTwinRotor(item.partName)
    const options = twin && !preferred.length ? available : preferred
    setRows(options)
    if (options.length === 1) {
      setChoice('0')
      await save(item, options[0])
    } else if (!options.length) setMessage('Needs review · No matching station on this line.')
  })
  return <section className="panel part-dest"><header><div><small>Part destinations</small><h2>{profile.modelName}</h2></div>
    {close && <button type="button" disabled={busy} onClick={close}>Close</button>}</header>
    <div className="dest-table"><table><thead><tr>{['Type','Part No','Part Name','Line','Section','Group','Station'].map(label => <th scope="col" key={label}>{label}</th>)}</tr></thead>
      <tbody>{profile.routes.map(r => <tr key={r.id}>{[r.balanceType,r.partNoCondition,r.partNameCondition,r.lineName,r.sectionName,r.groupName,r.stationName].map((value,i) => <td key={i}>{value || '—'}</td>)}</tr>)}</tbody></table></div>
    {profile.isActive && <div className="dest-workspace">
    <form onSubmit={e => { e.preventDefault(); load(async () => setParts(await rotorApi.profileParts(profile.id, wo.trim()))) }}>
      <label>Work order <input value={wo} disabled={busy} onChange={e => { setWo(e.target.value); setParts(null); setPart(null); setRows([]) }}/></label>
      <button disabled={busy || !wo.trim()}>Find parts</button>
    </form>
    {parts?.length === 0 && <p>No production results for this process and no matching parts in the WO detail.</p>}
    {parts?.map(item => <article key={item.id ?? JSON.stringify([item.partNo,item.partName])} className="dest-part">
      <div><strong>{item.partNo || 'Missing Part No'}</strong><span>{item.partName || 'Missing Part Name'}</span></div>
      <small>{item.lineName || (item.source === 'WO_DETAIL' ? 'WO detail · awaiting machine result' : 'Missing production line')}</small>
      <button disabled={busy || !item.id || !item.lineName || !item.partNo || !item.partName} onClick={() => resolve(item)}>Resolve station</button></article>)}
    {rows.length > 1 && <label>Station for {part.partNo} <select value={choice} disabled={busy} onChange={e => setChoice(e.target.value)}>
      <option value="">Select station</option>{rows.map((s,i) => <option key={i} value={i}>{[s.line,s.section,s.group,s.station].join(' / ')}</option>)}
    </select> <button disabled={busy || choice === ''} onClick={() => load(() => save(part, rows[Number(choice)]))}>Save station</button></label>}
    {part && profile.processType === 'ACTIVE_BALANCE' && isTwinRotor(part.partName) &&
      rows.some(row => !['ROTOR_BALANCE_F', 'ROTOR_BALANCE_R'].includes(row.group)) &&
      <VerifiedHistory key={wo} workOrder={wo.trim()} busy={busy} load={load}/>}
    {message && <p role="status">{message}</p>}
    </div>}
  </section>
}
