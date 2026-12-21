import { useEffect } from 'react'
import { navigate, parseRoute, useRoute } from '../useRoute.js'
import { systems } from '../data/dashboardData.js'

export function useAppNavigation(roles) {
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
  const activePage = route?.page === 'retention' ? 'wo-yield' : route?.page === 'machine-settings' ? 'system-jobs' : route?.page
  const setPage = page => navigate(['wo-yield','model-profiles','upcoming-wo','system-jobs'].includes(page)
    ? '/' + page : '/' + systemKey + '/' + page)
  const changeSystem = key => navigate('/' + key + '/overview')
  return { path, route, systemKey, system, globalWorkOrderPage, navigationSystemKey,
    canManageSettings, headerSystem, activePage, setPage, changeSystem }
}
