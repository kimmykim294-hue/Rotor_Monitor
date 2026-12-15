import { useSyncExternalStore } from 'react'

const changed = 'rotor:navigate'
function subscribe(listener) {
  window.addEventListener('popstate', listener)
  window.addEventListener(changed, listener)
  return () => {
    window.removeEventListener('popstate', listener)
    window.removeEventListener(changed, listener)
  }
}
export function navigate(path, { replace = false } = {}) {
  if (path === window.location.pathname + window.location.search) return
  const current = window.history.state || {}
  window.history.replaceState({ ...current, rotorScroll: { x: window.scrollX || 0, y: window.scrollY || 0 } }, '', window.location.pathname + window.location.search)
  window.history[replace ? 'replaceState' : 'pushState'](
    replace ? current : { rotorFrom: window.location.pathname + window.location.search }, '', path,
  )
  window.dispatchEvent(new Event(changed))
  window.scrollTo(0, 0)
}
export function goBackOr(fallback) {
  const previous = window.history.state?.rotorFrom
  if (typeof previous === 'string' && parseRoute(previous)) window.history.back()
  else navigate(fallback, { replace: true })
}
export function useRoute() {
  return useSyncExternalStore(subscribe, () => window.location.pathname + window.location.search)
}
export function parseRoute(path) {
  path=path.split('?')[0]
  if(/^\/wo-yield\/?$/.test(path))return {systemKey:null,page:'wo-yield',id:null}
  if(/^\/model-profiles\/?$/.test(path))return {systemKey:null,page:'model-profiles',id:null}
  if(/^\/upcoming-wo\/?$/.test(path))return {systemKey:null,page:'upcoming-wo',id:null}
  if(/^\/system-jobs\/?$/.test(path))return {systemKey:null,page:'system-jobs',id:null}
  if(/^\/system-jobs\/machine-settings\/?$/.test(path))return {systemKey:null,page:'machine-settings',id:null}
  if(/^\/retention\/?$/.test(path))return {systemKey:null,page:'retention',id:null}
  const retention=/^\/(balance|magnet)\/retention\/?$/.exec(path)
  if(retention)return {systemKey:null,page:'retention',id:null}
  const pageMatch = /^\/(balance|magnet)\/(overview|machines|wo-yield|trace|issues)\/?$/.exec(path)
  const machineMatch = /^\/(balance|magnet)\/machine\/([^/]+)\/?$/.exec(path)
  const machineHistoryMatch = /^\/(balance|magnet)\/machine\/([^/]+)\/production-history\/?$/.exec(path)
  const machineResultsMatch = /^\/(balance|magnet)\/machine\/([^/]+)\/results\/?$/.exec(path)
  const recordMatch = /^\/(balance|magnet)\/record\/([^/]+)\/?$/.exec(path)
  if (!pageMatch && !machineMatch && !machineHistoryMatch && !machineResultsMatch && !recordMatch) return null
  try {
    if (recordMatch) return { systemKey: recordMatch[1], page: 'record', id: decodeURIComponent(recordMatch[2]) }
    if (machineHistoryMatch) return { systemKey: machineHistoryMatch[1], page: 'machine-history', id: decodeURIComponent(machineHistoryMatch[2]) }
    if (machineResultsMatch) return { systemKey: machineResultsMatch[1], page: 'machine-results', id: decodeURIComponent(machineResultsMatch[2]) }
    if (machineMatch) return { systemKey: machineMatch[1], page: 'machine', id: decodeURIComponent(machineMatch[2]) }
    return { systemKey: pageMatch[2] === 'wo-yield' ? null : pageMatch[1], page: pageMatch[2], id: null }
  } catch { return null }
}
