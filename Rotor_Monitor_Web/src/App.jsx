import { useEffect, useState } from 'react'
import './App.css'
import './Observatory.css'
import { Sidebar, Topbar } from './components/Dashboard.jsx'
import { systems } from './data/dashboardData.js'
import { rotorApi, toMachineCard } from './api/rotorApi.js'
import { useOverviewStream } from './hooks/useOverviewStream.js'
import { useApiResource } from './hooks/useApiResource.js'
import { useDashboardRealtime } from './hooks/useDashboardRealtime.js'
import { useAlarmSound } from './hooks/useAlarmSound.js'
import Overview from './pages/Overview.jsx'
import TracePage from './pages/TracePage.jsx'
import MachineDetail from './pages/MachineDetail.jsx'
import WorkOrderYield from './pages/WorkOrderYield.jsx'
import { installScrollRestoration } from './utils/scrollRestoration.js'
import WorkOrderRetentionPage from './pages/WorkOrderRetentionPage.jsx'
import BalanceRecordDetail from './pages/BalanceRecordDetail.jsx'
import MachineProductionHistory from './pages/MachineProductionHistory.jsx'
import MachineResultHistory from './pages/MachineResultHistory.jsx'
import Machines from './pages/Machines.jsx'
import { goBackOr, navigate, parseRoute, useRoute } from './useRoute.js'
import { effectiveMachineStatus } from './utils/machineStatus.js'
import { latestMachineState } from './utils/latestMachineState.js'
import { auth, photoUrl } from './auth.js'
import LoginPage from './pages/LoginPage.jsx'
import ProductionIssues from './pages/ProductionIssues.jsx'
import ModelProfiles from './pages/ModelProfiles.jsx'
import UpcomingWorkOrders from './pages/UpcomingWorkOrders.jsx'
import MesBell from './components/MesBell.jsx'
import SystemJobs from './pages/SystemJobs.jsx'
import MachineSettings from './pages/MachineSettings.jsx'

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
  const path = useRoute()
  const route = parseRoute(path)
  useEffect(() => {
    if (path === '/') navigate('/balance/overview', { replace: true })
    const oldDetail = /^\/(balance|magnet)\/machines\/([^/]+)\/?$/.exec(path)
    if (oldDetail) navigate(`/${oldDetail[1]}/machine/${oldDetail[2]}`, { replace: true })
  }, [path])

  const systemKey = route?.systemKey ?? 'balance'
  const system = systems[systemKey]
  const globalWorkOrderPage = route?.page === 'wo-yield' || route?.page === 'retention' || route?.page === 'model-profiles' || route?.page === 'upcoming-wo' || route?.page === 'system-jobs' || route?.page === 'machine-settings'
  const canManageSettings = roles.some(role => ['admin', 'rotor_admin'].includes(role.toLowerCase()))
  const navigationSystemKey = globalWorkOrderPage ? '' : systemKey
  const headerSystem = globalWorkOrderPage ? { ...system, name: 'All Production' } : system
  const [overviewDays, setOverviewDays] = useState(1)
  const [overviewDate, setOverviewDate] = useState('')
  const [statusNow, setStatusNow] = useState(() => Date.now())
  useEffect(() => {
    const updateClock = () => { if (document.visibilityState === 'visible') setStatusNow(Date.now()) }
    const timer = window.setInterval(updateClock, 10000)
    document.addEventListener('visibilitychange', updateClock)
    return () => { window.clearInterval(timer); document.removeEventListener('visibilitychange', updateClock) }
  }, [systemKey])
  const { changes, transport, machineRevisions, machineStates, connected } =
    useDashboardRealtime(true, system.processType)
  useAlarmSound(machineStates, system.processType, route?.page === 'machines')
  const liveDashboard = useOverviewStream(transport, connected,
    route?.page === 'overview' && !overviewDate, overviewDays, system.processType)
  const historicalDashboard = useApiResource(options =>
    route?.page === 'overview' && overviewDate
      ? rotorApi.overview(1, system.processType, options, overviewDate)
      : Promise.resolve(null), [route?.page, overviewDate, system.processType])
  const dashboard = overviewDate && route?.page === 'overview' ? historicalDashboard : liveDashboard

  const liveMachineSource = dashboard.data?.machines || []
  const machines = liveMachineSource.map(item => {
        const machine = toMachineCard(item)
        const liveState = latestMachineState(item, machineStates[machine.id])
        const status = liveState?.processType&&liveState.processType!==system.processType?'Moved':liveState
          ? effectiveMachineStatus(liveState.status, liveState.lastHeartbeatAt, statusNow)
          : effectiveMachineStatus(machine.rawStatus, item.lastHeartbeatAt, statusNow)
        return { ...machine, status, rawStatus: status, statusMessage: ['Alarm', 'Maintenance', 'CALCULATE'].includes(status) ? (liveState ? liveState.message : machine.statusMessage) : null }
      })
  const openMachine = id => navigate(`/${systemKey}/machine/${encodeURIComponent(id)}`)
  const openRecord = eventId => navigate(`/${systemKey}/record/${encodeURIComponent(eventId)}`)
  const back = () => {
    const workOrder = route?.page === 'machine-results' && new URLSearchParams(window.location.search).get('workOrder')
    goBackOr(workOrder ? `/wo-yield?${new URLSearchParams({ workOrder })}` : `/${systemKey}/overview`)
  }

  let content
  if (!route) {
    content = <section className="panel api-state"><h1>Page not found</h1><p>The requested page or machine does not exist.</p><button onClick={() => navigate(`/${systemKey}/overview`)}>Go to overview</button></section>
  } else if (route.page === 'record') {
    content = <BalanceRecordDetail key={path} eventId={route.id} system={system} goBack={back}/>
  } else if (route.page === 'machine') {
    content = <MachineDetail key={path} machineId={route.id} machine={machines.find(item => item.id === route.id)} system={system} systemKey={systemKey} goBack={back} revision={machineRevisions[route.id] || 0} liveState={machineStates[route.id]} statusNow={statusNow}/>
  } else if (route.page === 'machine-history') {
    content = <MachineProductionHistory key={path} machineId={route.id} system={system} goBack={back}/>
  } else if (route.page === 'machine-results') {
    content = <MachineResultHistory key={path} machineId={route.id} system={system} systemKey={systemKey} goBack={back} revision={machineRevisions[route.id] || 0}/>
  } else if (route.page === 'overview') {
    content = <Overview key={path} days={overviewDate ? 1 : overviewDays} selectedDate={overviewDate} onDateChange={setOverviewDate} onDaysChange={value => { setOverviewDate(''); setOverviewDays(value) }} system={system} systemKey={systemKey} machines={machines} overview={dashboard.data} live={dashboard.live} outputSeries={dashboard.data?.productionOutput||[]} recentResults={dashboard.data?.recentActivity} loading={dashboard.loading} error={dashboard.error} openMachine={openMachine} openRecord={openRecord}/>
  } else if (route.page === 'issues') {
    content = <ProductionIssues key={systemKey} systemKey={systemKey} processType={system.processType} changes={changes}/>
  } else if (route.page === 'machines') {
    content = <Machines key={path} system={system} systemKey={systemKey} machineStates={machineStates} statusNow={statusNow} changes={changes} openMachine={openMachine}/>
  } else if (route.page === 'wo-yield') {
    content = <WorkOrderYield key={path} canApprove={canManageSettings}/>
  } else if (route.page === 'retention') {
    content = <WorkOrderRetentionPage system={headerSystem}/>
  } else if (route.page === 'model-profiles') {
    content = <ModelProfiles/>
  } else if (route.page === 'upcoming-wo') {
    content = <UpcomingWorkOrders/>
  } else if (route.page === 'system-jobs') {
    content = <SystemJobs key={path} canManageSettings={canManageSettings}/>
  } else if (route.page === 'machine-settings') {
    content = <MachineSettings canManageSettings={canManageSettings}/>
  } else {
    content = <TracePage key={path} system={system} systemKey={systemKey} changes={changes} onOpenRecord={openRecord}/>
  }

  return <div className="shell" style={{ '--accent': system.accent }}>
    <Sidebar systemKey={navigationSystemKey} machineCount={dashboard.data?.machineStatus?.total} changeSystem={key => navigate(`/${key}/overview`)} page={route?.page === 'retention' ? 'wo-yield' : route?.page === 'machine-settings' ? 'system-jobs' : route?.page} setPage={page => navigate(page === 'wo-yield' ? '/wo-yield' : page === 'model-profiles' ? '/model-profiles' : page === 'upcoming-wo' ? '/upcoming-wo' : page === 'system-jobs' ? '/system-jobs' : `/${systemKey}/${page}`)} username={username} roles={roles} photo={photo} onLogout={onLogout}/>
    <main><Topbar system={headerSystem} connected={route?.page === 'overview' ? dashboard.live : connected} username={username} roles={roles} photo={photo}><MesBell transport={transport} connected={connected} username={username}/></Topbar><div className="workspace">{content}</div></main>
  </div>
}
