import { auth } from '../auth.js'

const configuredBase = import.meta.env.VITE_API_BASE_URL?.replace(/\/$/, '')
export const apiBaseUrl = configuredBase || `${window.location.protocol}//${window.location.hostname}:5098`

async function request(path, options, { noContent = false, rawResponse = false } = {}) {
  const requestToken=auth.token()
  const response = await fetch(`${apiBaseUrl}${path}`, {
    ...options,
    headers: { Accept: 'application/json', ...(requestToken ? { Authorization: `Bearer ${requestToken}` } : {}), ...options?.headers },
    credentials: 'include',
  })
  if (response.status === 404 && options?.method !== 'DELETE' && !noContent && !rawResponse) return null
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    const error = new Error(problem?.error || problem?.detail || problem?.message || problem?.title || `API request failed (${response.status})`)
    error.status = response.status
    error.code = problem?.code || null
    error.detail = problem
    const mesOnlyRequest = path.startsWith('/mes-session') || path.includes('/mes-archive/')
    if (response.status === 401 && path !== '/auth/login' && !mesOnlyRequest && requestToken && auth.token()===requestToken) auth.clear()
    throw error
  }
  if (rawResponse) return response
  if (response.status === 204) return null
  if (options?.method === 'DELETE') throw new Error(`Deletion was not confirmed by the API (HTTP ${response.status}).`)
  if (noContent) return null
  return response.json()
}

async function download(path, options) {
  const requestToken = auth.token()
  const response = await fetch(`${apiBaseUrl}${path}`, {
    ...options,
    headers: { ...(requestToken ? { Authorization: `Bearer ${requestToken}` } : {}), ...options?.headers },
    credentials: 'include',
  })
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    throw new Error(problem?.error || problem?.detail || problem?.message || problem?.title || `Export failed (${response.status})`)
  }
  return { blob: await response.blob(), disposition: response.headers.get('Content-Disposition') }
}

function queryString(values) {
  const query = new URLSearchParams()
  Object.entries(values || {}).forEach(([key, value]) => {
    if (value !== undefined && value !== null && value !== '') query.set(key, value)
  })
  const text = query.toString()
  return text ? `?${text}` : ''
}

export const rotorApi = {
  closeWorkOrderProcess: (workOrder, body) => request(`/work-orders/${encodeURIComponent(workOrder)}/complete-process`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body)
  }),
  openOrders: (filters, options) => request(`/dashboard/open-orders${queryString(filters)}`, options),
  machineSettings: async options => {
    try {
      const response = await request('/machine-settings', { ...options, cache: 'no-store' }, { rawResponse: true })
      const etag = response.headers.get('ETag')
      if (!etag) throw new Error('The API did not expose the settings version.')
      return { settings: await response.json(), etag }
    } catch (error) {
      if (error.code === 'MACHINE_SETTINGS_UNPUBLISHED') return { settings: null, etag: null }
      throw error
    }
  },
  saveMachineSettings: (json, etag) => request('/admin/machine-settings', {
    method: 'PUT',
    headers: { 'Content-Type': 'application/json', ...(etag ? { 'If-Match': etag } : { 'If-None-Match': '*' }) },
    body: json,
  }, { noContent: true }),
  mesRoutes: (filters, options) => request('/api/mes/routes' + queryString(filters), options),
  routeTrace: (wo, tab, filters, options) => request('/api/mes/routes/' + encodeURIComponent(wo) + '/' + tab + queryString(filters), options),
  systemJobs: (filters, options) => request(`/system/jobs${queryString(filters)}`, options),
  databaseStorage: (filters, options) => request(`/system/database/storage${queryString(filters)}`, options),
  mesDeliveryQueue: (filters, options) => request(`/system/mes-delivery-queue${queryString(filters)}`, options),
  cancelMesDelivery: (resultId, updatedAt) => request('/system/mes-delivery-queue/' + resultId + '/cancel', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ updatedAt }),
  }),
  mesFailureStatus: options => request('/system/mes-delivery-failures/status', options),
  mesDeliveryFailures: (filters, options) => request(`/system/mes-delivery-failures${queryString(filters)}`, options),
  setMesFailureHidden: (resultId, updatedAt, hidden) => request(`/system/mes-delivery-failures/${resultId}/visibility`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ updatedAt, hidden }),
  }),
  mesFailureOrders: () => request('/system/mes-delivery-failures/orders'),
  recheckMesDeliveries: workOrder => request(`/system/mes-delivery-failures/recheck${queryString({ workOrder })}`, { method: 'POST' }),
  incompleteProductionData: (filters, options) => request(`/system/production-data-incomplete${queryString(filters)}`, options),
  planningPreparation: (filters, options) => request(`/system/planning-preparation${queryString(filters)}`, options),
  machineDurations: (filters, options) => request(`/dashboard/machine-durations${queryString(filters)}`, options),
  upcomingPlanning: (filters, options) => request(`/planning/upcoming${queryString(filters)}`, options),
  planningLines: options => request('/planning/lines', options),
  planningStatus: options => request('/planning/status', options),
  syncPlanning: (days = 7) => request(`/planning/sync${queryString({ days })}`, { method: 'POST' }),
  searchPlanningWorkOrder: workOrder => request(`/planning/search-work-order${queryString({ workOrder })}`, { method: 'POST' }),
  login: (username, password) => request('/auth/login', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ username, password }),
  }),
  loginMesSession: (username, password, options) => request('/auth/mes-session', {
    ...options, method: 'POST', headers: { 'Content-Type': 'application/json', ...options?.headers },
    body: JSON.stringify({ username, password }),
  }),
  logout: () => request('/mes-session', { method: 'DELETE' }),
  me: (options) => request('/auth/me', options),
  mesSession: () => request('/mes-session'),
  updateMachineLocation: (machineId, location) => request(`/machines/${encodeURIComponent(machineId)}/location`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ location }),
  }),
  profilePhoto: (options) => request('/auth/profile-photo',options),
  overview: (days = 1, processType = 'ACTIVE_BALANCE', options, date) => request(`/dashboard/overview${queryString({ days, processType, date })}`, options),
  rankingHistory: (filters, options) => request(`/operator-performance/ranking-history${queryString(filters)}`, options),
  operatorLeaderboard: (filters, options) => request(`/operator-performance/leaderboard${queryString(filters)}`, options),
  operatorPerformance: (operatorId, filters, options) => request(`/operator-performance/operators/${encodeURIComponent(operatorId)}${queryString(filters)}`, options),
  workOrderOperators: (workOrder, filters, options) => request(`/operator-performance/work-orders/${encodeURIComponent(workOrder)}/operators${queryString(filters)}`, options),
  machineOperatorHourly: (machineId, filters, options) => request(`/operator-performance/machines/${encodeURIComponent(machineId)}/hourly${queryString(filters)}`, options),
  productionIssues: (includeResolved = false, page = 1, options, processType, cursor) => request(`/production-issues${queryString({ includeResolved, page, processType, cursor })}`, options),
  issueActions: (id, options) => request(`/production-issues/${id}/actions`, options),
  acknowledgeIssue: (id, lastSeenAt) => request(`/production-issues/${id}/acknowledge`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ lastSeenAt }),
  }),
  resolveIssue: (id, correctedWorkOrder, note) => request(`/production-issues/${id}/resolve`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ correctedWorkOrder, note }),
  }),
  machines: (filters, options) => request(`/dashboard/machines${queryString(filters)}`, options),
  deleteMachine: id => request(`/machines/${encodeURIComponent(id)}`, { method: 'DELETE' }),
  workOrderRetention: (filters, options) => request(`/work-orders/retention${queryString(filters)}`, options),
  statusStatistics: (machineId, status, days, options, processType) => request(`/machines/${encodeURIComponent(machineId)}/status-statistics${queryString({ status, days, processType })}`, options),
  machineProcessHistory: (machineId, page, options) => request(`/machines/${encodeURIComponent(machineId)}/process-history${queryString({ page })}`, options),
  calibrationStatistics: (machineId, days, options) => request(`/machines/${encodeURIComponent(machineId)}/calibration-statistics${queryString({ days })}`, options),
  dashboardWorkOrders: (filters, options) => request(`/dashboard/work-orders${queryString(filters)}`, options),
  productionOutput: (filters) => request(`/dashboard/production-output${queryString(filters)}`),
  machine: (machineId, filters) => request(`/machines/${encodeURIComponent(machineId)}/summary${queryString(filters)}`),
  machineDashboard: (machineId, filters, options) => request(`/machines/${encodeURIComponent(machineId)}/dashboard${queryString(filters)}`, options),
  machineParameterTrend: (machineId, filters, options) => request(`/machines/${encodeURIComponent(machineId)}/parameter-trend${queryString(filters)}`, options),
  machineResults: (machineId, filters, options) => request(`/machines/${encodeURIComponent(machineId)}/results${queryString(filters)}`, options),
  machineOpCycleTime: (machineId, filters, options) => request(`/machines/${encodeURIComponent(machineId)}/op-cycle-time${queryString(filters)}`, options),
  exportMachineResults: (machineId, filters, options) => download(`/machines/${encodeURIComponent(machineId)}/results/export${queryString(filters)}`, options),
  machineProductionHistory: (machineId, filters) => request(`/machines/${encodeURIComponent(machineId)}/production-history${queryString(filters)}`),
  machineActivityTimeline: (machineId, filters, options) => request(`/machines/${encodeURIComponent(machineId)}/activity-timeline${queryString(filters)}`, options),
  extensionHistory: (scope, options) => request('/admin/work-orders/production-extension' + queryString(scope), options),
  approveExtension: body => request('/admin/work-orders/production-extension', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  }),
  weightDistribution: (workOrder, processType, groupBy, options) => request(`/work-orders/${encodeURIComponent(workOrder)}/weight-distribution${queryString({ processType, groupBy })}`, options),
  archivedMachinePage: (wo, filters, options) => request(`/work-orders/${encodeURIComponent(wo)}/archive${queryString(filters)}`, options),
  workOrderYield: (workOrder, options) => request(`/work-orders/${encodeURIComponent(workOrder)}/yield`, options),
  exportParts: (filters, options) => request(`/work-orders/results/export-parts${queryString(filters)}`, options),
  exportWorkOrder: filters => download('/work-orders/results/export', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(filters),
  }),
  modelProfiles: (filters, options) => request(`/model-profiles${queryString(filters)}`, options),
  modelProfileInventory: (filters, options) => request(`/model-profiles/inventory${queryString(filters)}`, options),
  mesGroupCatalog: (filters, options) => request(`/model-profiles/group-catalog${queryString(filters)}`, options),
  mesTrialResults: (filters, options) => request(`/model-profiles/trial-results${queryString(filters)}`, options),
  mesTrialStations: (id, options) => request(`/model-profiles/trial-stations/${encodeURIComponent(id)}?configuring=true`, options),
  profileDetail: (id, options) => request(`/model-profiles/${encodeURIComponent(id)}`, options),
  profileStationOptions: id => request(`/model-profiles/trial-stations/${encodeURIComponent(id)}?configuring=true`),
  profileParts: (id, workOrder) => request(`/model-profiles/${id}/parts${queryString({workOrder})}`),
  savePartStation: (id, resultId, station) => request(`/model-profiles/${id}/parts/${resultId}`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(station),
  }),
  initializeRotorHistory: body => request('/model-profiles/verified-rotor-history', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  }),
  rotorHistory: workOrder => request(`/model-profiles/rotor-history${queryString({workOrder})}`),
  routeRecovery: (id, options) => request(`/model-profiles/deliveries/${id}/recovery`, options),
  recheckSerial: (id, updatedAt) => request(`/model-profiles/deliveries/${id}/recovery/recheck`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ updatedAt }),
  }),
  recoverRoute: (id, station, updatedAt, queueOnly = false) => request(`/model-profiles/deliveries/${id}/recovery`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ station, updatedAt, queueOnly }),
  }),
  retryDelivery: id => request(`/model-profiles/deliveries/${id}/retry`, { method: 'POST' }, { noContent: true }),
  deliveryHistory: (id,options) => request(`/model-profiles/deliveries/${id}/history`,options),
  deliveryPlan: (id,options) => request(`/model-profiles/deliveries/${id}/plan`,options),
  sendMesTrial: (id, stations) => request(`/model-profiles/trial-send/${encodeURIComponent(id)}`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(stations),
  }),
  updateMesGroup: (groupName, processType, status, newGroupName) => request(`/model-profiles/group-catalog/${encodeURIComponent(groupName)}`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ processType, status, newGroupName }),
  }),
  importExistingModelProfiles: (modelName, processType) => request('/model-profiles/import-existing', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ modelName, processType }),
  }),
  discoverModelProfile: (workOrder, processType, options) => request('/model-profiles/discover', {
    ...options, method: 'POST', headers: { 'Content-Type': 'application/json', ...options?.headers },
    body: JSON.stringify({ workOrder, ...(processType ? { processType } : {}) }),
  }),
  createModelProfile: body => request('/model-profiles', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  }),
  updateModelProfile: (id, body) => request(`/model-profiles/${id}`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  }),
  confirmModelProfile: id => request(`/model-profiles/${id}/confirm`, { method: 'POST' }),
  confirmDiscoveredModelProfile: body => request('/model-profiles/confirm-discovered', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  }),
  deactivateModelProfile: id => request(`/model-profiles/${id}/deactivate`, { method: 'POST' }),
  workOrderResults: (workOrder, filters, options) => request(`/work-orders/${encodeURIComponent(workOrder)}/results${queryString(filters)}`, options),
  mesArchiveScope: (workOrder, options) => request(`/work-orders/${encodeURIComponent(workOrder)}/mes-archive/scope`,options),
  mesArchiveSearch: (workOrder, body, options) => request(`/work-orders/${encodeURIComponent(workOrder)}/mes-archive/search`, {
    ...options,
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  }),
  results: (filters, options) => request(`/production-results${queryString(filters)}`, options),
  result: (eventId, options) => request(`/production-results/${encodeURIComponent(eventId)}`, options),
}

export function toUiStatus(status) {
  const normalized = String(status || '').trim().toUpperCase()
  const statuses = {
    RUN: 'Online',
    OFFLINE: 'Offline',
    STANDBY: 'Idle',
    ERROR: 'Alarm',
    RUNNING: 'Online',
    ONLINE: 'Online',
    IDLE: 'Idle',
    IDEL: 'Idle',
    MAINTENANCE: 'Maintenance',
    CALCULATE: 'CALCULATE',
    CALCULAT: 'CALCULATE',
    ALARM: 'Alarm',
    MOVED: 'Moved',
  }
  return statuses[normalized] || 'Idle'
}

export function toMachineCard(item) {
  return {
    ...item,
    id: item.machineId,
    name: item.machineName,
    deviceName: item.deviceName,
    status: toUiStatus(item.status),
    rawStatus: item.status,
    statusMessage: item.statusMessage || item.message || null,
    speed: Math.round(item.averageRpm || 0),
    output: item.output || 0,
    model: item.currentWorkOrder || 'No active WO',
  }
}

export function formatDateTime(value) {
  if (!value) return '—'
  return new Intl.DateTimeFormat('en-GB', {
    dateStyle: 'medium', timeStyle: 'medium', timeZone: 'Asia/Bangkok',
  }).format(new Date(value))
}

export function formatTime(value) {
  if (!value) return '—'
  return new Intl.DateTimeFormat('en-GB', {
    hour: '2-digit', minute: '2-digit', second: '2-digit', timeZone: 'Asia/Bangkok',
  }).format(new Date(value))
}

export function formatCycleTime(value) {
  if (value == null || value === '') return '—'
  const numeric = Number(value)
  if (!Number.isFinite(numeric)) return '—'
  return `${numeric.toLocaleString(undefined, { maximumFractionDigits: 3 })} sec`
}

export function formatOpCycleTime(seconds) {
  if (!Number.isFinite(seconds)) return '—'
  if (seconds > 0 && seconds < 1) return seconds < 0.001 ? '<0.001 sec' : `${seconds.toFixed(3)} sec`
  if (seconds < 60) return formatCycleTime(seconds)
  const rounded = Math.round(seconds)
  const hours = Math.floor(rounded / 3600)
  const minutes = Math.floor(rounded % 3600 / 60)
  return `${hours ? `${hours}h ` : ''}${minutes}m ${String(rounded % 60).padStart(2, '0')}s`
}

export function toLogRow(item) {
  return {
    extensionNo: item.extensionNo,
    mesStatus: item.mesStatus,
    mesDetail: item.mesDetail,
    mesLock: item.mesLock,
    mesDeliveryId: item.mesDeliveryId,
    eventId: item.eventId,
    time: formatTime(item.resultAt),
    operation: item.operatorId || '—',
    partNo: item.partNo?.trim(),
    serial: item.serialNumber,
    work: item.workOrder,
    model: item.model || '—',
    machine: item.macAddress ?? item.machineId,
    machineName: item.machineName || item.macAddress || item.machineId || '—',
    shift: item.shift,
    output: item.result === 'NG' ? 'TEST FAIL' : item.result,
    cycleTime: formatCycleTime(item.cycleTimeSeconds),
    opCycleTime: formatOpCycleTime(item.opCycleActiveSeconds),
    opCycleDescription: item.opCycleTimeSeconds == null ? undefined : item.opCycleActiveSeconds == null
      ? `${formatOpCycleTime(item.opCycleTimeSeconds)} between results · No Online status recorded at receipt`
      : `${formatOpCycleTime(item.opCycleTimeSeconds)} between results · Online at receipt`,
    end: formatTime(item.resultAt),
  }
}
