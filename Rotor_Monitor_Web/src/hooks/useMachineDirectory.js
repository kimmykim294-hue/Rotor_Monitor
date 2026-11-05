/* eslint-disable react-hooks/exhaustive-deps */
import { useEffect, useState } from 'react'

// One request at a time; refresh 30s after completion, only while visible.
export function useMachineDirectory(loader, dependencies) {
  const [state, setState] = useState({ data: null, error: '', loading: true })
  const key = JSON.stringify(dependencies)
  useEffect(() => {
    let disposed = false
    let inFlight = false
    let timer
    const controller = new AbortController()
    setState({ data: null, error: '', loading: true })
    const load = async () => {
      if (disposed || inFlight || document.visibilityState !== 'visible') return
      clearTimeout(timer)
      inFlight = true
      try {
        const data = await loader({ signal: controller.signal })
        if (!disposed) setState({ data, error: '', loading: false })
      } catch (error) {
        if (!disposed && error.name !== 'AbortError') setState(previous => ({ ...previous, error: error.message, loading: false }))
      } finally {
        inFlight = false
        if (!disposed) timer = setTimeout(load, 30000)
      }
    }
    const visible = () => { if (document.visibilityState === 'visible') load() }
    load()
    document.addEventListener('visibilitychange', visible)
    return () => { disposed = true; controller.abort(); clearTimeout(timer); document.removeEventListener('visibilitychange', visible) }
  }, [key])
  return state
}
