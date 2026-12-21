import { useEffect, useRef, useState } from 'react'
import * as signalR from '@microsoft/signalr'
import { apiBaseUrl } from '../api/rotorApi.js'
import { auth } from '../auth.js'

function isAuthenticationFailure(error) {
  return error?.statusCode === 401 || error?.statusCode === 403 || /\b(?:401|403)\b/.test(error?.message || '')
}

function isTokenExpired() {
  try {
    const payload = auth.token().split('.')[1]
    if (!payload) return false
    const claims = JSON.parse(atob(payload.replace(/-/g, '+').replace(/_/g, '/')))
    return Number.isFinite(claims.exp) && Date.now() >= claims.exp * 1000 + 60000
  } catch {
    return false
  }
}

export function useDashboardRealtime(enabled = true, processType = null, production = true) {
  const processRef=useRef(processType)
  useEffect(()=>{processRef.current=processType},[processType])
  const [resync, setResync] = useState(0)
  const [changes, setChanges] = useState(null)
  const [transport, setTransport] = useState(null)
  const [machineRevisions, setMachineRevisions] = useState({})
  const [machineStates, setMachineStates] = useState({})
  const [connected, setConnected] = useState(false)
  useEffect(() => {
    if (!transport || !connected || !production) return
    let stopped = false
    let retry
    const subscribe = () => transport.invoke('SubscribeProductionEvents').catch(() => {
      if (!stopped) retry = window.setTimeout(subscribe, 5000)
    })
    subscribe()
    return () => {
      stopped = true
      window.clearTimeout(retry)
      transport.invoke('UnsubscribeProductionEvents').catch(() => {})
    }
  }, [transport, connected, production])
  const refreshTimer = useRef(null)
  const stateTimer = useRef(null)
  const pendingMachines = useRef(new Set())
  const pendingStates = useRef({})
  const knownStatuses = useRef({})
  const knownHeartbeats = useRef({})

  useEffect(() => {
    if (!enabled) return undefined
    let disposed = false
    let retryTimer = null
    let retryDelay = 5000
    const connection = new signalR.HubConnectionBuilder()
      .withUrl(`${apiBaseUrl}/hubs/dashboard`, { accessTokenFactory: () => auth.token() })
      .withAutomaticReconnect({
        nextRetryDelayInMilliseconds: context => {
          if (!auth.token() || isTokenExpired() || isAuthenticationFailure(context.retryReason)) return null
          return [2000, 5000, 15000, 30000][context.previousRetryCount] ?? null
        },
      })
      .configureLogging(signalR.LogLevel.Warning)
      .build()
    const serials = new Set()
    let issueChanged = false
    let directoryChanged = false
    let unknownSerial = false
    const resultChanged = (payload, force = false) => {
      if(!force && processRef.current && payload?.processType && payload.processType!==processRef.current)return
      if (force || !payload?.machineId) directoryChanged = true
      if (payload?.machineId) pendingMachines.current.add(payload.machineId)
      if (!force && payload?.machineId) {
        if (payload.serialNumber) serials.add(payload.serialNumber)
        else unknownSerial = true
        if (payload.disposition && payload.disposition !== 'PRODUCTION') issueChanged = true
      }
      if (refreshTimer.current !== null) return
      refreshTimer.current = window.setTimeout(() => {
        refreshTimer.current = null
        const machines = [...pendingMachines.current]
        pendingMachines.current.clear()
        setChanges({ machines, serials: new Set(serials), issueChanged, directoryChanged, unknownSerial })
        serials.clear()
        issueChanged = false
        directoryChanged = false
        unknownSerial = false
        if (machines.length) setMachineRevisions(current => Object.fromEntries([...Object.entries(current), ...machines.map(id => [id, (current[id] || 0) + 1])]))
      }, 1000)
    }
    const stateChanged = payload => {
      if (!payload?.machineId) return
      const signature = `${payload.processType || ''}\u0000${payload.status || ''}\u0000${payload.message || ''}\u0000${payload.machineVersion || ''}`
      const heartbeatTime = Date.parse(payload.lastHeartbeatAt || '')
      const previousTime = knownHeartbeats.current[payload.machineId] || 0
      if (Number.isFinite(heartbeatTime) && heartbeatTime <= previousTime) return
      const changed = knownStatuses.current[payload.machineId] !== signature
      if (!changed && Number.isFinite(heartbeatTime) && heartbeatTime - previousTime < 30000) return
      knownStatuses.current[payload.machineId] = signature
      if (changed) resultChanged({ machineId: payload.machineId },true)
      if (Number.isFinite(heartbeatTime)) knownHeartbeats.current[payload.machineId] = heartbeatTime
      pendingStates.current[payload.machineId] = payload
      if (stateTimer.current !== null) return
      stateTimer.current = window.setTimeout(() => {
        stateTimer.current = null
        const updates = pendingStates.current
        pendingStates.current = {}
        setMachineStates(current => ({ ...current, ...updates }))
      }, 300)
    }
    const refreshAll = () => {
      issueChanged = true
      unknownSerial = true
      setResync(value => value + 1)
      resultChanged({}, true)
    }
    connection.on('RefreshProduction', refreshAll)
    connection.on('ProductionResultReceived', resultChanged)
    connection.on('WorkOrderCompleted', resultChanged)
    connection.on('MachineStateChanged', stateChanged)
    connection.onreconnecting(() => setConnected(false))
    connection.onreconnected(() => {
      retryDelay = 5000
      refreshAll()
      setConnected(true)
    })
    const scheduleRetry = error => {
      if (disposed) return
      setConnected(false)
      if (!auth.token() || isTokenExpired() || isAuthenticationFailure(error)) {
        if (auth.token()) auth.clear()
        return
      }
      window.clearTimeout(retryTimer)
      retryTimer = window.setTimeout(start, retryDelay + Math.random() * 1000)
      retryDelay = Math.min(retryDelay * 2, 60000)
    }
    const start = async () => {
      if (disposed || connection.state !== signalR.HubConnectionState.Disconnected) return
      try {
        await connection.start()

        if (!disposed) { retryDelay = 5000; setTransport(connection); setConnected(true) }
      } catch (error) {
        scheduleRetry(error)
      }
    }
    connection.onclose(scheduleRetry)
    start()
    return () => {
      disposed = true
      window.clearTimeout(retryTimer)
      window.clearTimeout(refreshTimer.current)
      window.clearTimeout(stateTimer.current)
      refreshTimer.current = null
      stateTimer.current = null
      connection.stop()
    }
  }, [enabled])

  return { changes, transport, machineRevisions, machineStates, connected, resync }
}
