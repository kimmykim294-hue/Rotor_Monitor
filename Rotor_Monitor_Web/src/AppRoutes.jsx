import { lazy } from 'react'
import Overview from './pages/Overview.jsx'
import { goBackOr, navigate } from './useRoute.js'

const TracePage = lazy(() => import('./pages/TracePage.jsx'))
const MachineDetail = lazy(() => import('./pages/MachineDetail.jsx'))
const WorkOrderYield = lazy(() => import('./pages/WorkOrderYield.jsx'))
const WorkOrderRetentionPage = lazy(() => import('./pages/WorkOrderRetentionPage.jsx'))
const BalanceRecordDetail = lazy(() => import('./pages/BalanceRecordDetail.jsx'))
const MachineProductionHistory = lazy(() => import('./pages/MachineProductionHistory.jsx'))
const MachineResultHistory = lazy(() => import('./pages/MachineResultHistory.jsx'))
const Machines = lazy(() => import('./pages/Machines.jsx'))
const ProductionIssues = lazy(() => import('./pages/ProductionIssues.jsx'))
const ModelProfiles = lazy(() => import('./pages/ModelProfiles.jsx'))
const UpcomingWorkOrders = lazy(() => import('./pages/UpcomingWorkOrders.jsx'))
const SystemJobs = lazy(() => import('./pages/SystemJobs.jsx'))
const MachineSettings = lazy(() => import('./pages/MachineSettings.jsx'))

export default function AppRoutes({ path, route, system, systemKey, machines, canManageSettings, headerSystem, dashboard, overviewDays, overviewDate, setOverviewDate, setOverviewDays, machineRevisions, machineStates, statusNow, changes, resync }) {
  const openMachine = id => navigate(`/${systemKey}/machine/${encodeURIComponent(id)}`)
  const openRecord = eventId => navigate(`/${systemKey}/record/${encodeURIComponent(eventId)}`)
  const back = () => {
    const workOrder = route?.page === 'machine-results' && new URLSearchParams(window.location.search).get('workOrder')
    goBackOr(workOrder ? `/wo-yield?${new URLSearchParams({ workOrder })}` : `/${systemKey}/overview`)
  }

  if (!route) {
    return <section className="panel api-state"><h1>Page not found</h1><p>The requested page or machine does not exist.</p><button onClick={() => navigate(`/${systemKey}/overview`)}>Go to overview</button></section>
  } else if (route.page === 'record') {
    return <BalanceRecordDetail key={path} eventId={route.id} system={system} goBack={back}/>
  } else if (route.page === 'machine') {
    return <MachineDetail key={path} machineId={route.id} machine={machines.find(item => item.id === route.id)} system={system} systemKey={systemKey} goBack={back} revision={resync + (machineRevisions[route.id] || 0)} liveState={machineStates[route.id]} statusNow={statusNow}/>
  } else if (route.page === 'machine-history') {
    return <MachineProductionHistory key={path} machineId={route.id} system={system} goBack={back}/>
  } else if (route.page === 'machine-results') {
    return <MachineResultHistory key={path} machineId={route.id} system={system} systemKey={systemKey} goBack={back} revision={resync + (machineRevisions[route.id] || 0)}/>
  } else if (route.page === 'overview') {
    return <Overview canCloseOrders={canManageSettings} key={path} days={overviewDate ? 1 : overviewDays} selectedDate={overviewDate} onDateChange={setOverviewDate} onDaysChange={value => { setOverviewDate(''); setOverviewDays(value) }} system={system} systemKey={systemKey} machines={machines} overview={dashboard.data} live={dashboard.live} outputSeries={dashboard.data?.productionOutput||[]} recentResults={dashboard.data?.recentActivity} loading={dashboard.loading} error={dashboard.error} openMachine={openMachine} openRecord={openRecord}/>
  } else if (route.page === 'issues') {
    return <ProductionIssues key={systemKey} systemKey={systemKey} processType={system.processType} changes={changes}/>
  } else if (route.page === 'machines') {
    return <Machines key={path} system={system} systemKey={systemKey} machineStates={machineStates} statusNow={statusNow} changes={changes} openMachine={openMachine}/>
  } else if (route.page === 'wo-yield') {
    return <WorkOrderYield key={path} canApprove={canManageSettings}/>
  } else if (route.page === 'retention') {
    return <WorkOrderRetentionPage system={headerSystem}/>
  } else if (route.page === 'model-profiles') {
    return <ModelProfiles/>
  } else if (route.page === 'upcoming-wo') {
    return <UpcomingWorkOrders/>
  } else if (route.page === 'system-jobs') {
    return <SystemJobs key={path} canManageSettings={canManageSettings}/>
  } else if (route.page === 'machine-settings') {
    return <MachineSettings canManageSettings={canManageSettings}/>
  } else {
    return <TracePage key={path} system={system} systemKey={systemKey} changes={changes} onOpenRecord={openRecord}/>
  }

}
