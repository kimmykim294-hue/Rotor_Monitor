import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { createServer } from '../Rotor_Monitor_Web/node_modules/vite/dist/node/index.js'

const require = createRequire(new URL('../Rotor_Monitor_Web/package.json', import.meta.url))
const React = require('react')
const { renderToStaticMarkup } = require('react-dom/server')
globalThis.window = { location: { protocol: 'http:', hostname: 'localhost' } }
const calls = []
let recordProcess='ACTIVE_BALANCE'
globalThis.processTestApi = {
  result:()=>({processType:recordProcess,disposition:'PRODUCTION',resultAt:new Date().toISOString(),
    balanceResult:{result:'PASS',measurements:null,cycleTimeSeconds:5},machine:{machineId:'MC',groupName:'G'},
    production:{serialNumber:'SERIAL',attemptNo:1,workOrder:'WO'},program:{}}),
  me: () => ({ canEditMachineLocation: false }),
  machineDashboard: (id, filters) => {
    calls.push(['dashboard', filters.processType])
    return { summary: {
      machine: { machineId: id, machineName: 'MC-01', currentProcessType: 'AUTO_INSERT_MAGNET_RUBBER', hasCurrentProduction: filters.processType !== 'ACTIVE_BALANCE', status: 'RUN', lastHeartbeatAt: new Date().toISOString(), currentWorkOrder: filters.processType === 'ACTIVE_BALANCE' ? 'BAL-WO' : 'INS-WO' },
      production: { output: filters.processType === 'ACTIVE_BALANCE' ? 1000 : 200, totalAttempts: 1000, averageRpm: 5000 },
      workOrder: null,
    }, productionOutput: { items: [] } }
  },
  machineResults: (id, filters) => { calls.push(['results', filters.processType]); return { items: [] } },
}
const server = await createServer({
  root: new URL('../Rotor_Monitor_Web', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1'),
  server: { middlewareMode: true, hmr: false }, appType: 'custom',
  plugins: [{ name: 'process-test-fixtures', enforce: 'pre', transform(code, id) {
    if (id.endsWith('/hooks/useApiResource.js')) return 'export function useApiResource(loader) { return { data: loader(), loading: false, error: "" } }'
    if (id.endsWith('/api/rotorApi.js')) return code.replace(/export const rotorApi = \{[\s\S]*?\n\}/, 'export const rotorApi = globalThis.processTestApi')
  } }],
})
try {
  const { default: MachineDetail } = await server.ssrLoadModule('/src/pages/MachineDetail.jsx')
  const { default: RecordDetail } = await server.ssrLoadModule('/src/pages/BalanceRecordDetail.jsx')
  const { systems } = await server.ssrLoadModule('/src/data/dashboardData.js')
  for (const systemKey of ['balance', 'magnet']) {
    calls.length = 0
    const html = renderToStaticMarkup(React.createElement(MachineDetail, {
      machineId: '001122334455', systemKey, system: systems[systemKey], goBack() {}, revision: 0, statusNow: Date.now(),
    }))
    assert.match(html, /aria-label="Machine process"/)
    assert.match(html, /Current process: Insert/)
    assert.match(html, /Today/); assert.match(html, /Last 7 days/); assert.match(html, /Last 30 days/)
    assert.ok(!html.includes('type="date"'), 'No new date input')
    assert.match(html, systemKey === 'balance' ? /BAL-WO/ : /INS-WO/)
    assert.match(html, systemKey === 'balance' ? /Latest Production/ : /Current Production/)
    assert.deepEqual(calls, [['dashboard', systems[systemKey].processType], ['results', systems[systemKey].processType]])
    console.log(`PASS: ${systemKey} renders original dashboard and period controls with scoped requests and explicit current process`)
    recordProcess=systems[systemKey].processType
    const recordHtml=renderToStaticMarkup(React.createElement(RecordDetail,{eventId:'test',system:systems[systemKey],goBack(){}}))
    assert.match(recordHtml,systemKey==='balance'?/Balance Result Detail/:/Insert Result Detail/)
    assert.equal(recordHtml.includes('Balance Measurement'),systemKey==='balance')
    assert.match(recordHtml,/Cycle Time/)
    console.log(`PASS: ${systemKey} result detail shows process-appropriate measurements`)
  }
} finally { await server.close(); delete globalThis.processTestApi }
