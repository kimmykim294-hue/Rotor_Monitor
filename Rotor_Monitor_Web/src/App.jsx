import { Suspense, useEffect, useMemo, useState } from 'react'
import './App.css'
import './Observatory.css'
import { Sidebar, Topbar } from './components/Dashboard.jsx'
import { rotorApi, toMachineCard } from './api/rotorApi.js'
import { useOverviewStream } from './hooks/useOverviewStream.js'
import { useApiResource } from './hooks/useApiResource.js'
import { useDashboardRealtime } from './hooks/useDashboardRealtime.js'
import { useAlarmSound } from './hooks/useAlarmSound.js'
import AppRoutes from './AppRoutes.jsx'

import { installScrollRestoration } from './utils/scrollRestoration.js'

import { useAppNavigation } from './hooks/useAppNavigation.js'
import { effectiveMachineStatus } from './utils/machineStatus.js'
import { latestMachineState } from './utils/latestMachineState.js'
import { auth, photoUrl } from './auth.js'
import LoginPage from './pages/LoginPage.jsx'

import MesBell from './components/MesBell.jsx'

if (typeof document !== 'undefined' && typeof window.ResizeObserver === 'function' && !window.__rotorScrollInstalled) {
  window.__rotorScrollInstalled = true
  installScrollRestoration(window, document)
}

export default function App() {
  const [session, setSession] = useState(() => auth.session())
  const [checking, setChecking] = useState(() => !!auth.token())
  const [fetchedPhoto, setFetchedPhoto] = useState('')
  const [roles, setRoles] = useState([])
  const [authError,setAuthError]=useState('')
  const [authRetry,setAuthRetry]=useState(0)
  useEffect(() => {
    const changed = () => { const next = auth.session(); setSession(next); setChecking(!!next?.token); setFetchedPhoto(''); setRoles([]) }
    window.addEventListener('rotor:auth-changed', changed)
    return () => window.removeEventListener('rotor:auth-changed', changed)
  }, [])
  useEffect(() => {
    if (!session?.token) return undefined
    let active = true
    const controller=new AbortController()
    const timeout=window.setTimeout(()=>controller.abort(),15000)
    rotorApi.me({signal:controller.signal}).then(profile => {
      if (!profile) throw new Error('Authentication endpoint unavailable')
      if (active) { setRoles(Array.isArray(profile.roles) ? profile.roles : []);setChecking(false);setAuthError('') }
    }).catch(error => {
      if(active) {
        if(error.status===401||error.status===403){auth.clear();setChecking(false)}
        else setAuthError('Unable to verify the session. Check the connection and retry.')
      }
    }).finally(()=>window.clearTimeout(timeout))
    if (!session.thumbnailPhoto) rotorApi.profilePhoto({signal:controller.signal}).then(result => {
      if (active) setFetchedPhoto(result?.thumbnailPhoto || '')
    }).catch(() => {})
    return () => { active = false;window.clearTimeout(timeout);controller.abort() }
  }, [session?.token, session?.thumbnailPhoto,authRetry])
  if (checking) return <div className="rotor-login-checking"><span className="rotor-login-mark" aria-hidden="true"><i/></span><p>{authError||'Checking session…'}</p>{authError&&<button onClick={()=>{setAuthError('');setAuthRetry(value=>value+1)}}>Retry</button>}</div>
  return session?.token ? <DashboardApp username={session.username} roles={roles} photo={photoUrl(session.thumbnailPhoto || fetchedPhoto)} onLogout={() => rotorApi.logout().finally(() => auth.clear())}/> : <LoginPage/>
}

function DashboardApp({ username, roles, photo, onLogout }) {
  const { path, route, systemKey, system, globalWorkOrderPage, navigationSystemKey,
    canManageSettings, headerSystem, activePage, setPage, changeSystem } = useAppNavigation(roles)
  const [overviewDays, setOverviewDays] = useState(1)
  const [overviewDate, setOverviewDate] = useState('')
  const livePage = !globalWorkOrderPage && !(route?.page === 'overview' && overviewDate)
  const [statusNow, setStatusNow] = useState(() => Date.now())
  useEffect(() => {
    if (!livePage) return
    const updateClock = () => { if (document.visibilityState === 'visible') setStatusNow(Date.now()) }
    const timer = window.setInterval(updateClock, 10000)
    document.addEventListener('visibilitychange', updateClock)
    return () => { window.clearInterval(timer); document.removeEventListener('visibilitychange', updateClock) }
  }, [systemKey, livePage])
  const { changes, transport, machineRevisions, machineStates, connected, resync } =
    useDashboardRealtime(true, system.processType, livePage)
  useAlarmSound(machineStates, system.processType, route?.page === 'machines')
  const liveDashboard = useOverviewStream(transport, connected,
    route?.page === 'overview' && !overviewDate, overviewDays, system.processType)
  const historicalDashboard = useApiResource(options =>
    route?.page === 'overview' && overviewDate
      ? rotorApi.overview(1, system.processType, options, overviewDate)
      : Promise.resolve(null), [route?.page, overviewDate, system.processType])
  const dashboard = overviewDate && route?.page === 'overview' ? historicalDashboard : liveDashboard

  const machines = useMemo(() => (dashboard.data?.machines || []).map(item => {
        const machine = toMachineCard(item)
        const liveState = latestMachineState(item, machineStates[machine.id])
        const status = liveState?.processType&&liveState.processType!==system.processType?'Moved':liveState
          ? effectiveMachineStatus(liveState.status, liveState.lastHeartbeatAt, statusNow)
          : effectiveMachineStatus(machine.rawStatus, item.lastHeartbeatAt, statusNow)
        return { ...machine, status, rawStatus: status, statusMessage: ['Alarm', 'Maintenance', 'CALCULATE'].includes(status) ? (liveState ? liveState.message : machine.statusMessage) : null }
      }), [dashboard.data, machineStates, statusNow, system.processType])
  return <div className="shell" style={{ '--accent': system.accent }}>
    <Sidebar systemKey={navigationSystemKey} machineCount={dashboard.data?.machineStatus?.total} changeSystem={changeSystem} page={activePage} setPage={setPage} username={username} roles={roles} photo={photo} onLogout={onLogout}/>
    <main><Topbar system={headerSystem} connected={route?.page === 'overview' ? dashboard.live : connected} username={username} roles={roles} photo={photo}><MesBell transport={transport} connected={connected} username={username}/></Topbar><div className="workspace"><Suspense fallback={<div role="status">Loading page...</div>}><AppRoutes {...{ path, route, system, systemKey, machines, canManageSettings, headerSystem, dashboard, overviewDays, overviewDate, setOverviewDate, setOverviewDays, machineRevisions, machineStates, statusNow, changes, resync }}/></Suspense></div></main>
  </div>
}
