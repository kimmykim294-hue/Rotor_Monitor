import { auth } from '../auth.js'

const configuredBase = import.meta.env.VITE_API_BASE_URL?.replace(/\/$/, '')
export const apiBaseUrl = configuredBase || `${window.location.protocol}//${window.location.hostname}:5098`

async function request(path, options) {
  const response = await fetch(`${apiBaseUrl}${path}`, {
    ...options,
    headers: { Accept: 'application/json', ...(auth.token() ? { Authorization: `Bearer ${auth.token()}` } : {}), ...options?.headers },
    credentials: 'include',
  })
  if (response.status === 404) return null
  if (!response.ok) {
    const problem = await response.json().catch(() => null)
    const error = new Error(problem?.error || problem?.title || `API request failed (${response.status})`)
    error.status = response.status
    if (response.status === 401 && path !== '/auth/login' &&
        !path.startsWith('/mes-session') && !path.includes('/mes-archive/')) auth.clear()
    throw error
  }
  if (response.status === 204) return null
  return response.json()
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
  login: (username, password) => request('/auth/login', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ username, password }),
  }),
  me: () => request('/auth/me'),
  updateMachineLocation: (machineId, location) => request(`/machines/${encodeURIComponent(machineId)}/location`, {
    method: 'PUT', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ location }),
  }),
  profilePhoto: () => request('/auth/profile-photo'),
  overview: (days = 1, processType = 'ACTIVE_BALANCE', options) => request(`/dashboard/overview${queryString({ days, processType })}`, options),
  productionIssues: (includeResolved = false, page = 1) => request(`/production-issues${queryString({ includeResolved, page })}`),
  issueActions: (id) => request(`/production-issues/${id}/actions`),
  acknowledgeIssue: (id, lastSeenAt) => request(`/production-issues/${id}/acknowledge`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ lastSeenAt }),
  }),
  resolveIssue: (id, correctedWorkOrder, note) => request(`/production-issues/${id}/resolve`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ correctedWorkOrder, note }),
  }),
  machines: (filters) => request(`/dashboard/machines${queryString(filters)}`),
  workOrderRetention: (filters) => request(`/work-orders/retention${queryString(filters)}`),
  statusStatistics: (machineId, status, days, options) => request(`/machines/${encodeURIComponent(machineId)}/status-statistics${queryString({ status, days })}`, options),
  calibrationStatistics: (machineId, days, options) => request(`/machines/${encodeURIComponent(machineId)}/calibration-statistics${queryString({ days })}`, options),
  dashboardWorkOrders: (filters) => request(`/dashboard/work-orders${queryString(filters)}`),
  productionOutput: (filters) => request(`/dashboard/production-output${queryString(filters)}`),
  machine: (machineId, filters) => request(`/machines/${encodeURIComponent(machineId)}/summary${queryString(filters)}`),
  machineDashboard: (machineId, filters) => request(`/machines/${encodeURIComponent(machineId)}/dashboard${queryString(filters)}`),
  machineParameterTrend: (machineId, filters) => request(`/machines/${encodeURIComponent(machineId)}/parameter-trend${queryString(filters)}`),
  machineResults: (machineId, filters) => request(`/machines/${encodeURIComponent(machineId)}/results${queryString(filters)}`),
  machineProductionHistory: (machineId, filters) => request(`/machines/${encodeURIComponent(machineId)}/production-history${queryString(filters)}`),
  machineActivityTimeline: (machineId, filters) => request(`/machines/${encodeURIComponent(machineId)}/activity-timeline${queryString(filters)}`),
  workOrder: (workOrder, processType) => request(`/work-orders/${encodeURIComponent(workOrder)}/summary${queryString({ processType })}`),
  completeWorkOrderProcess: (workOrder, processType, operationCode, expectedUpdatedAt, note) => request(`/work-orders/${encodeURIComponent(workOrder)}/complete-process`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ processType, operationCode, expectedUpdatedAt, note }),
  }),
  workOrderResults: (workOrder, filters) => request(`/work-orders/${encodeURIComponent(workOrder)}/results${queryString(filters)}`),
  mesArchiveScope: (workOrder) => request(`/work-orders/${encodeURIComponent(workOrder)}/mes-archive/scope`),
  mesArchiveSearch: (workOrder, body) => request(`/work-orders/${encodeURIComponent(workOrder)}/mes-archive/search`, {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body),
  }),
  mesSession: () => request('/mes-session'),
  mesLogin: (username, password) => request('/mes-session/login', {
    method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ username, password }),
  }),
  mesLogout: () => request('/mes-session', { method: 'DELETE' }),
  results: (filters) => request(`/production-results${queryString(filters)}`),
  result: (eventId) => request(`/production-results/${encodeURIComponent(eventId)}`),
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
  }
  return statuses[normalized] || 'Idle'
}

export function toMachineCard(item) {
  return {
    ...item,
    id: item.machineId,
    name: item.machineName,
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

export function toLogRow(item) {
  return {
    eventId: item.eventId,
    time: formatTime(item.resultAt),
    operation: item.operatorId || '—',
    serial: item.serialNumber,
    work: item.workOrder,
    model: item.model || '—',
    machine: item.machineId,
    machineName: item.machineName || item.machineId || '—',
    shift: item.shift,
    output: item.result,
    start: '—',
    end: formatTime(item.resultAt),
  }
}
