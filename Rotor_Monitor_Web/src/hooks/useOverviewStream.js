import { useEffect, useRef, useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'

// Snapshot pushes are authoritative. HTTP is only a bounded, single-flight fallback.
export function useOverviewStream(transport, connected, enabled, days, processType = 'ACTIVE_BALANCE') {
  const [resource, setResource] = useState({ data: null, days: null, processType: null, error: '', live: false })
  const requestSchedule = useRef({ key: null, next: 0 })
  useEffect(() => {
    if (!enabled) return undefined
    let disposed = false
    let visible = document.visibilityState === 'visible'
    let lastCheck = 0
    let version = null
    let generatedAt = 0
    let generation = 0
    let controller = null
    let subscribing = false
    // Render an HTTP snapshot immediately; SignalR remains authoritative for updates.
    // The API caches this response, so opening the page does not wait 8-10 seconds for
    // the first broadcast round and does not recompute per connected browser.
    const requestKey = `${processType}:${days}`
    if (requestSchedule.current.key !== requestKey)
      requestSchedule.current = { key: requestKey, next: 0 }
    // Connection changes restart this effect, but must preserve the HTTP cooldown.
    // If cleanup cancelled an initial request, allow a bounded recovery after 8s.
    let nextFallback = Math.min(requestSchedule.current.next, Date.now() + 8000)
    const active = () => !disposed && visible
    const subscribe = async () => {
      if (!active() || !connected || subscribing) return
      subscribing = true
      try { await transport.invoke('SubscribeOverview', days, processType) }
      catch { nextFallback = Math.min(nextFallback, Date.now() + 1000) }
      finally { subscribing = false }
    }
    const snapshot = message => {
      if (!active() || message.days !== days || message.processType !== processType || !message.data) return
      const timestamp = Date.parse(message.generatedAt)
      if (!Number.isFinite(timestamp) || timestamp < generatedAt) return
      generatedAt = timestamp
      version = message.version
      lastCheck = Date.now()
      nextFallback = Date.now() + 20000
      generation++
      controller?.abort()
      setResource({ data: message.data, days, processType, error: '', live: true })
    }
    const checked = message => {
      if (!active() || message.days !== days || message.processType !== processType) return
      if (message.version !== version) { subscribe(); return }
      lastCheck = Date.now()
      setResource(current => current.live ? current : { ...current, live: true, error: '' })
    }
    const fallback = async () => {
      if (active() && lastCheck && Date.now() - lastCheck >= 20000)
        setResource(current => current.live ? { ...current, live: false } : current)
      if (!active() || controller || Date.now() < nextFallback) return
      if (connected && lastCheck && Date.now() - lastCheck < 20000) return
      nextFallback = Date.now() + 30000 + Math.random() * 10000
      requestSchedule.current.next = nextFallback
      const requestGeneration = generation
      const requestController = new AbortController()
      controller = requestController
      const timeout = window.setTimeout(() => requestController.abort(), 15000)
      setResource(current => ({ ...current, live: false }))
      try {
        const data = await rotorApi.overview(days, processType, { signal: requestController.signal })
        if (!data) throw new Error('Overview is unavailable')
        if (active() && requestGeneration === generation) {
          version = null
          setResource({ data, days, processType, error: '', live: false })
        }
      } catch (error) {
        if (active() && requestGeneration === generation)
          setResource(current => ({ data: current.days === days && current.processType === processType ? current.data : null, days, processType, error: error.name === 'AbortError' ? 'Overview request timed out. Retrying automatically.' : error.message, live: false }))
      } finally {
        window.clearTimeout(timeout)
        if (controller === requestController) controller = null
      }
    }
    const visibilityChanged = () => {
      visible = document.visibilityState === 'visible'
      if (visible) {
        lastCheck = 0
        nextFallback = Date.now() + (connected ? 8000 : 0)
        subscribe()
      } else {
        generation++
        controller?.abort()
        if (connected) transport.invoke('UnsubscribeOverview').catch(() => {})
      }
    }
    transport?.on('OverviewSnapshot', snapshot)
    transport?.on('OverviewChecked', checked)
    document.addEventListener('visibilitychange', visibilityChanged)
    subscribe()
    fallback()
    const timer = window.setInterval(fallback, 1000)
    return () => {
      disposed = true
      controller?.abort()
      window.clearInterval(timer)
      document.removeEventListener('visibilitychange', visibilityChanged)
      transport?.off('OverviewSnapshot', snapshot)
      transport?.off('OverviewChecked', checked)
      if (connected) transport.invoke('UnsubscribeOverview').catch(() => {})
    }
  }, [transport, connected, enabled, days, processType])
  const matches = resource.days === days && resource.processType === processType
  const data = matches ? resource.data : null
  const error = matches || resource.days === null ? resource.error : ''
  return { data, loading: enabled && !data && !error, error, live: !!data && connected && resource.live }
}
