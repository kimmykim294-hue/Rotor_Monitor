import http from 'k6/http'
import { check, sleep } from 'k6'
import { Trend } from 'k6/metrics'

const overviewLatency = new Trend('overview_latency', true)
const baseUrl = __ENV.BASE_URL || 'http://localhost:5098'
const authToken = __ENV.AUTH_TOKEN || ''

export const options = {
  scenarios: {
    dashboards: {
      executor: 'constant-vus',
      vus: Number(__ENV.DASHBOARD_USERS || 100),
      duration: __ENV.DURATION || '5m',
    },
  },
  thresholds: {
    http_req_failed: ['rate<0.01'],
    overview_latency: ['p(95)<500'],
  },
}

export default function () {
  const response = http.get(`${baseUrl}/dashboard/overview?days=1`, {
    headers: authToken ? { Authorization: `Bearer ${authToken}` } : {},
    tags: { endpoint: 'dashboard-overview' },
  })
  overviewLatency.add(response.timings.duration)
  check(response, { 'overview returns 200': value => value.status === 200 })
  sleep(30)
}
