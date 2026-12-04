import { useEffect, useRef, useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'
import ProfileDestinations from './ProfileDestinations.jsx'

export default function ProfileDetailsDialog({ id, close, edit, editor, busy, changeStatus, onSaved }) {
  const dialog = useRef(null)
  const [profile, setProfile] = useState(null)
  const [error, setError] = useState('')
  const [retry, setRetry] = useState(0)
  useEffect(() => {
    const element = dialog.current
    element.showModal()
    return () => element.close()
  }, [])
  useEffect(() => {
    const controller = new AbortController()
    rotorApi.profileDetail(id, { signal: controller.signal }).then(value => {
      if (!controller.signal.aborted) setProfile(value)
    }).catch(reason => {
      if (!controller.signal.aborted) setError(reason.message)
    })
    return () => controller.abort()
  }, [id, retry])
  return <dialog ref={dialog} className="profile-detail-dialog" aria-label="Profile details"
    onCancel={event => { event.preventDefault(); if (!busy) close() }}>
    <header><div><small>Saved profile</small><h2>{profile?.modelName || 'Profile details'}</h2></div>
      <button onClick={close} disabled={busy} aria-label="Close profile details">×</button></header>
    {editor ? editor(setProfile) : error ? <div role="alert">{error} <button onClick={()=>{setError('');setRetry(value=>value+1)}}>Retry</button></div>
      : !profile ? <p role="status">Loading profile details…</p> : <>
        <dl>{[['Process',profile.processType],['Source WO',profile.sourceWorkOrder],['Status',profile.status],['Description',profile.modelDescription]].map(([key,value])=><div key={key}><dt>{key}</dt><dd>{value || '—'}</dd></div>)}</dl>
        <ProfileDestinations profile={profile} onSaved={updated=>{setProfile(updated);onSaved()}}/>
        {profile.isActive && <footer>
          <button disabled={busy} onClick={async()=>{if(await changeStatus(profile,'deactivate')) close()}}>Deactivate</button>
          {profile.routes.length<=1 && <button disabled={busy} onClick={()=>edit(profile)}>Edit profile</button>}
          {profile.status!=='CONFIRMED' && <button disabled={busy} onClick={async()=>{if(await changeStatus(profile,'confirm')) close()}}>Confirm profile</button>}
        </footer>}
      </>}
  </dialog>
}
