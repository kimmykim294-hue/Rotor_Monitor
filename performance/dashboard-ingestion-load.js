import http from 'k6/http'
import { check, sleep } from 'k6'
import { Trend, Rate } from 'k6/metrics'

const baseUrl = __ENV.BASE_URL || 'http://localhost:5098'
const authToken = __ENV.AUTH_TOKEN || ''
const duration = __ENV.DURATION || '1m'
const headers = {
  'Content-Type': 'application/json',
  ...(authToken ? { Authorization: `Bearer ${authToken}` } : {}),
}
const overviewLatency = new Trend('overview_latency', true)
const ingestionLatency = new Trend('ingestion_latency', true)
const ingestionFailures = new Rate('ingestion_failures')

export const options = {
  scenarios: {
    dashboards: {
      executor: 'constant-vus',
      exec: 'dashboard',
      vus: Number(__ENV.DASHBOARD_USERS || 100),
      duration,
    },
    ingestion: {
      executor: 'constant-arrival-rate',
      exec: 'ingest',
      rate: Number(__ENV.INGESTION_RATE || 20),
      timeUnit: '1s',
      duration,
      preAllocatedVUs: Number(__ENV.INGESTION_VUS || 30),
      maxVUs: Number(__ENV.INGESTION_MAX_VUS || 100),
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    overview_latency: ['p(95)<500'],
    ingestion_latency: ['p(95)<1000'],
    ingestion_failures: ['rate<0.01'],
  },
}

export function dashboard() {
  const response = http.get(`${baseUrl}/dashboard/overview?days=1`, { headers })
  overviewLatency.add(response.timings.duration)
  check(response, { 'overview returns 200': value => value.status === 200 })
  sleep(30)
}

export function ingest() {
  const machineNumber = (__VU - 1) % 100 + 1
  const suffix = `${__VU}-${__ITER}-${Date.now()}-${Math.floor(Math.random() * 1e9)}`
  const eventId = uuid()
  const at = new Date().toISOString()
  const payload = JSON.stringify({
    eventId,
    resultAt: at,
    machine: {
      machineId: `LOAD-M${String(machineNumber).padStart(3, '0')}`,
      machineName: `Load machine ${machineNumber}`,
      groupName: 'LOAD',
      lineName: `LINE-${(machineNumber - 1) % 10 + 1}`,
      stationName: `STATION-${machineNumber}`,
      operatorId: 'LOAD-OPERATOR',
      macAddress: null,
    },
    production: {
      workOrder: `LOAD-WO-${String(machineNumber).padStart(3, '0')}`,
      serialNumber: `LOAD-LIVE-${suffix}`,
      partNo: 'LOAD-PART',
      partName: 'Load-test part',
    },
    program: { subProgram: 'LOAD', subProgramVersion: '1.0' },
    balanceResult: {
      result: Math.random() < 0.9 ? 'PASS' : 'FAIL',
      cycleTimeSeconds: 12,
      failure: null,
      measurements: { RPM_Ref: 1500 },
    },
    traceability: null,
    source: { sourceLogId: `load-${suffix}`, testItemFilePath: null, logDataFilePath: null },
  })
  const response = http.post(`${baseUrl}/production-results`, payload, { headers })
  ingestionLatency.add(response.timings.duration)
  ingestionFailures.add(response.status !== 202)
  check(response, { 'ingestion returns 202': value => value.status === 202 })
}

function uuid() {
  return 'xxxxxxxx-xxxx-4xxx-yxxx-xxxxxxxxxxxx'.replace(/[xy]/g, value => {
    const random = Math.floor(Math.random() * 16)
    return (value === 'x' ? random : (random & 0x3) | 0x8).toString(16)
  })
}
