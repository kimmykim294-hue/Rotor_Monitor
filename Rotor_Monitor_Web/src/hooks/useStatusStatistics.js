/* eslint-disable react-hooks/set-state-in-effect */
import { useEffect, useState } from 'react'
import { rotorApi } from '../api/rotorApi.js'

// Deliberately independent of heartbeat, production revisions and polling timers.
export function useStatusStatistics(machineId, days, status = 'CALCULATE', processType = 'ACTIVE_BALANCE') {
  const [refresh, setRefresh] = useState(0)
  const [state, setState] = useState({ key: '', data: null, loading: true, error: '' })
  const key = `${machineId}:${status}:${days}:${processType}`

  useEffect(() => {
    const controller = new AbortController()
    let active = true
    let timedOut = false
    const timeout = window.setTimeout(() => {
      timedOut = true
      controller.abort()
    }, 15000)
    setState(previous => ({ key, data: previous.key === key ? previous.data : null, loading: true, error: '' }))
    rotorApi.statusStatistics(machineId, status, days, { signal: controller.signal }, processType)
      .then(data => {
        if (active) setState({ key, data, loading: false, error: data ? '' : 'Status statistics unavailable.' })
      })
      .catch(error => {
        if (active) setState(previous => ({ ...previous, loading: false,
          error: timedOut ? 'Request timed out. Please retry.' : error.message || 'Unable to load status statistics.' }))
      })
      .finally(() => window.clearTimeout(timeout))
    return () => {
      active = false
      window.clearTimeout(timeout)
      controller.abort()
    }
  }, [machineId, days, status, key, refresh, processType])

  // Never show the previous period's values under the newly selected period.
  const current = state.key === key ? state : { data: null, loading: true, error: '' }
  return { ...current, reload: () => setRefresh(value => value + 1) }
}
