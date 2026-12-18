import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { rotorApi } from '../api/rotorApi.js'
import { navigate } from '../useRoute.js'
import './MesBell.css'

import { failureChange, severity } from './mesAlert.js'

const titles = ['All clear', 'MES delivery failed', 'MES warning · 15 min+', 'MES critical · 1 hour+']

function playMessage(context) {
  if (context?.state !== 'running') return
  const start = context.currentTime + 0.01
  for (const [offset, frequency] of [[0, 659.25], [0.14, 987.77]]) {
    const time = start + offset
    const tone = context.createOscillator()
    const volume = context.createGain()
    tone.frequency.value = frequency
    volume.gain.setValueAtTime(0, time)
    volume.gain.linearRampToValueAtTime(0.13, time + 0.012)
    volume.gain.exponentialRampToValueAtTime(0.0001, time + 0.36)
    tone.connect(volume).connect(context.destination)
    tone.start(time)
    tone.stop(time + 0.37)
  }
}

export default function MesBell({ transport, connected, username }) {
  const audio = useRef(null)
  useEffect(() => {
    const Audio = window.AudioContext || window.webkitAudioContext
    if (!Audio) return
    function unlock() {
      try {
        audio.current ??= new Audio()
        if (audio.current.state === 'suspended') audio.current.resume().catch(() => {})
      } catch { /* Visual alerts remain available without audio. */ }
    }
    window.addEventListener('click', unlock, true)
    window.addEventListener('keydown', unlock, true)
    return () => {
      window.removeEventListener('click', unlock, true)
      window.removeEventListener('keydown', unlock, true)
      audio.current?.close().catch(() => {})
      audio.current = null
    }
  }, [])

  const [status, setStatus] = useState(null)
  const [toast, setToast] = useState(null)
  const [offline, setOffline] = useState(false)
  useEffect(() => {
    const key = 'rotor:mesAlerts:' + username
    let previous
    try { previous = JSON.parse(sessionStorage.getItem(key)) } catch { /* Storage unavailable */ }
    let latest
    let offset = 0
    const controller = new AbortController()
    function update(snapshot) {
      if (controller.signal.aborted || (latest && snapshot.checkedAt < latest.checkedAt)) return
      if (snapshot !== latest) {
        offset = Date.parse(snapshot.checkedAt) - Date.now()
        latest = snapshot
        setOffline(false)
      }
      const now = Date.now() + offset
      if (previous?.ids === snapshot.ids && previous.level === severity(snapshot, now)) return
      const { level, count, added, notify } = failureChange(previous, snapshot, now)
      const current = { ids: snapshot.ids, level }
      setStatus({ level, count })
      if (notify) {
        setToast({ level, added: previous ? added : 0 })
        if (previous && added > 0) {
          try { playMessage(audio.current) } catch { /* Keep the notification visible. */ }
        }
      } else if (level < previous?.level || count < previous?.ids.length) setToast(null)
      previous = current
      try { sessionStorage.setItem(key, JSON.stringify(current)) } catch { /* Keep in memory */ }
    }
    async function refresh() {
      try {
        const snapshot = await rotorApi.mesFailureStatus({ signal: controller.signal })
        if (!snapshot) throw new Error('Status unavailable')
        update(snapshot)
      } catch {
        if (!controller.signal.aborted) setOffline(true)
      }
    }
    transport?.on('MesFailuresChanged', update)
    refresh()
    const poll = setInterval(refresh, connected ? 60000 : 10000)
    const clock = setInterval(() => { if (latest) update(latest) }, 5000)
    return () => {
      controller.abort()
      transport?.off('MesFailuresChanged', update)
      clearInterval(poll)
      clearInterval(clock)
    }
  }, [transport, connected, username])

  useEffect(() => {
    if (!toast) return
    const timer = setTimeout(() => setToast(null), 9000)
    return () => clearTimeout(timer)
  }, [toast])

  function open() {
    setToast(null)
    navigate('/system-jobs?panel=failures')
    window.dispatchEvent(new Event('rotor:openFailures'))
  }
  const label = offline ? 'MES status unavailable' : status
    ? 'MES delivery failures · ' + status.count + ' · ' + titles[status.level] : 'Loading MES delivery failures'
  return <>
    <button type="button" className="mes-bell" data-level={status?.level} title={label} aria-label={label} onClick={open}>
      <svg width="21" height="21" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
        <path d="M18 9a6 6 0 0 0-12 0c0 6-3 6-3 8h18c0-2-3-2-3-8M10 21h4M12 2v1"/>
      </svg>
      {(offline || status?.count > 0) && <b>{offline ? '?' : status.count}</b>}
    </button>
    {toast && status && createPortal(<div className="mes-alert" data-level={toast.level} role="status">
      <button className="mes-alert-close" aria-label="Dismiss notification" onClick={() => setToast(null)}>×</button>
      <strong>{titles[toast.level]}</strong>
      <p>{toast.added > 0 && toast.added + ' new · '}{status.count ? status.count + ' pending' : 'No visible MES delivery failures'}</p>
      <button className="mes-alert-link" onClick={open}>View MES delivery failures →</button>
    </div>, document.body)}
  </>
}
