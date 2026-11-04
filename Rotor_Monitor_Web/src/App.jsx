import { useEffect, useState } from 'react'
import './App.css'
import './Observatory.css'
import { Sidebar, Topbar } from './components/Dashboard.jsx'
import { systems } from './data/dashboardData.js'
import { rotorApi, toMachineCard } from './api/rotorApi.js'
import { useOverviewStream } from './hooks/useOverviewStream.js'
import { useDashboardRealtime } from './hooks/useDashboardRealtime.js'
import { useAlarmSound } from './hooks/useAlarmSound.js'
import Overview from './pages/Overview.jsx'
import TracePage from './pages/TracePage.jsx'
import MachineDetail from './pages/MachineDetail.jsx'
import QueryWorkOrder from './pages/QueryWorkOrder.jsx'
import WorkOrderRetentionPage from './pages/WorkOrderRetentionPage.jsx'
import BalanceRecordDetail from './pages/BalanceRecordDetail.jsx'
import MachineProductionHistory from './pages/MachineProductionHistory.jsx'
import MachineResultHistory from './pages/MachineResultHistory.jsx'
import Machines from './pages/Machines.jsx'
import { navigate, parseRoute, useRoute } from './useRoute.js'
import { effectiveMachineStatus } from './utils/machineStatus.js'
import { auth, photoUrl } from './auth.js'
import LoginPage from './pages/LoginPage.jsx'
import ProductionIssues from './pages/ProductionIssues.jsx'

export default function App() {
  const [session, setSession] = useState(() => auth.session())
  const [checking, setChecking] = useState(() => !!auth.token())
  const [fetchedPhoto, setFetchedPhoto] = useState('')
  const [profile, setProfile] = useState(null)
  useEffect(() => {
    const changed = () => { const next = auth.session(); setSession(next); setChecking(!!next?.token); setFetchedPhoto(''); setProfile(null) }
    window.addEventListener('rotor:auth-changed', changed)
    return () => window.removeEventListener('rotor:auth-changed', changed)
  }, [])
  useEffect(() => {
    if (!session?.token) return undefined
    let active = true
    rotorApi.me().then(profile => {
      if (!profile) throw new Error('Authentication endpoint unavailable')
      if (active) { setProfile(profile); setChecking(false) }
    }).catch(() => {
      if (active) { auth.clear(); setChecking(false) }
    })
    if (!session.thumbnailPhoto) rotorApi.profilePhoto().then(result => {
      if (active) setFetchedPhoto(result?.thumbnailPhoto || '')
    }).catch(() => {})
    return () => { active = false }
  }, [session?.token, session?.thumbnailPhoto])
  if (checking) return <div className="rotor-login-checking"><span className="rotor-login-mark" aria-hidden="true"><i/></span><p>Checking session…</p></div>
  return session?.token ? <DashboardApp username={session.username} photo={photoUrl(session.thumbnailPhoto || fetchedPhoto)} canCloseWorkOrderProcess={profile?.canCloseWorkOrderProcess === true} onLogout={() => auth.clear()}/> : <LoginPage/>
}

function DashboardApp({ username, photo, canCloseWorkOrderProcess, onLogout }) {
  const path = useRoute()
  const route = parseRoute(path)
  useEffect(() => {
    if (path === '/') navigate('/balance/overview', { replace: true })
    const oldDetail = /^\/(balance|magnet)\/machines\/([^/]+)\/?$/.exec(path)
    if (oldDetail) navigate(`/${oldDetail[1]}/machine/${oldDetail[2]}`, { replace: true })
  }, [path])

  const systemKey = route?.systemKey ?? 'balance'
  const system = systems[systemKey]
  const isBalance = systemKey === 'balance'
  const [overviewDays, setOverviewDays] = useState(1)
  const [statusNow, setStatusNow] = useState(() => Date.now())
  useEffect(() => {
    const updateClock = () => { if (document.visibilityState === 'visible') setStatusNow(Date.now()) }
    const timer = window.setInterval(updateClock, 10000)
    document.addEventListener('visibilitychange', updateClock)
    return () => { window.clearInterval(timer); document.removeEventListener('visibilitychange', updateClock) }
  }, [isBalance])
  const { revision, transport, machineRevisions, workOrderRevisions, machineStates, statusRevision, connected } =
    useDashboardRealtime(true)
  useAlarmSound(machineStates, system.processType, route?.page === 'machines')
  const dashboard = useOverviewStream(isBalance ? transport : null, isBalance ? connected : false,
    route?.page === 'overview', overviewDays, system.processType)

  const liveMachineSource = dashboard.data?.machines || []
  const machines = liveMachineSource.map(item => {
        const machine = toMachineCard(item)
        const liveState = machineStates[machine.id]
        const status = liveState
          ? effectiveMachineStatus(liveState.status, liveState.lastHeartbeatAt, statusNow)
          : effectiveMachineStatus(machine.rawStatus, item.lastHeartbeatAt, statusNow)
        return { ...machine, status, rawStatus: status, statusMessage: ['Alarm', 'Maintenance', 'CALCULATE'].includes(status) ? (liveState ? liveState.message : machine.statusMessage) : null }
      })
  const machineExists = route?.page !== 'overview' || dashboard.loading || machines.some(item => item.id === route?.id)
  const openMachine = id => navigate(`/${systemKey}/machine/${encodeURIComponent(id)}`)
  const openRecord = eventId => navigate(`/${systemKey}/record/${encodeURIComponent(eventId)}`)
  const back = () => {
    const previous = window.history.state?.rotorFrom
    if (parseRoute(previous)?.systemKey === systemKey) window.history.back()
    else navigate(`/${systemKey}/overview`, { replace: true })
  }

  let content
  if (!route || (route.page === 'machine' && !machineExists)) {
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
    content = <Overview key={path} days={overviewDays} onDaysChange={setOverviewDays} system={system} systemKey={systemKey} machines={machines} overview={dashboard.data} live={dashboard.live} outputSeries={dashboard.data?.productionOutput||[]} recentResults={dashboard.data?.recentActivity} loading={dashboard.loading} error={dashboard.error} openMachine={openMachine} openRecord={openRecord}/>
  } else if (route.page === 'issues' && isBalance) {
    content = <ProductionIssues revision={revision}/>
  } else if (route.page === 'machines') {
    content = <Machines key={path} system={system} systemKey={systemKey} machineStates={machineStates} statusNow={statusNow} statusRevision={statusRevision} openMachine={openMachine}/>
  } else if (route.page === 'query-wo') {
    content = <QueryWorkOrder key={path} systemKey={systemKey} system={system} revisions={workOrderRevisions} canCloseWorkOrderProcess={canCloseWorkOrderProcess}/>
  } else if (route.page === 'retention' && isBalance) {
    content = <WorkOrderRetentionPage system={system}/>
  } else {
    content = <TracePage key={path} system={system} systemKey={systemKey} revision={revision} onOpenRecord={openRecord}/>
  }

  return <div className="shell" style={{ '--accent': system.accent }}>
    <Sidebar systemKey={systemKey} machineCount={machines.length} changeSystem={key => navigate(`/${key}/overview`)} page={route?.page === 'retention' ? 'query-wo' : route?.page} setPage={page => navigate(`/${systemKey}/${page}`)} username={username} photo={photo} onLogout={onLogout}/>
    <main><Topbar system={system} connected={isBalance ? (route?.page === 'overview' ? dashboard.live : connected) : null} username={username} photo={photo}/><div className="workspace">{content}</div></main>
  </div>
}
