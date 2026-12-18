import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { createServer } from '../Rotor_Monitor_Web/node_modules/vite/dist/node/index.js'

const require = createRequire(new URL('../Rotor_Monitor_Web/package.json', import.meta.url))
const React = require('react')
const { renderToStaticMarkup } = require('react-dom/server')
globalThis.window = { location: { protocol: 'http:', hostname: 'localhost' } }
const calls = []
let dashboardPeriod
let recordProcess='ACTIVE_BALANCE'
globalThis.processTestApi = {
  result:()=>({processType:recordProcess,disposition:'PRODUCTION',resultAt:new Date().toISOString(),
    balanceResult:{result:'PASS',measurements:recordProcess === 'ACTIVE_BALANCE' ? null : {Gav: 3, Ang: 127.25, RPM_Ref: 2456},cycleTimeSeconds:5},machine:{machineId:'MC',groupName:'G'},
    production:{serialNumber:'SERIAL',attemptNo:1,workOrder:'WO'}}),
  me: () => ({ canEditMachineLocation: false }),
  machineDashboard: (id, filters) => {
    dashboardPeriod = { from: filters.from, to: filters.to }
    calls.push(['dashboard', filters.processType])
    return { summary: {
      machine: { machineId: id, machineName: 'MC-01', currentProcessType: 'AUTO_INSERT_MAGNET_RUBBER', hasCurrentProduction: filters.processType !== 'ACTIVE_BALANCE', status: 'RUN', lastHeartbeatAt: new Date().toISOString(), currentWorkOrder: filters.processType === 'ACTIVE_BALANCE' ? 'BAL-WO' : 'INS-WO' },
      production: { output: filters.processType === 'ACTIVE_BALANCE' ? 1000 : 200, totalAttempts: 1000, averageRpm: 5000 },
      workOrder: null,
    }, productionOutput: { items: [] } }
  },
  machineResults: (id, filters) => { calls.push(['results', filters.processType]); return { items: [{
    eventId: 'test', serialNumber: 'SN1', resultAt: '2026-12-16T01:00:00Z', result: 'PASS',
    mesDeliveryId: 1, mesStatus: filters.processType === 'ACTIVE_BALANCE' ? 'SENT' : 'WAITING_MES_UNLOCK',
  }] } },
  machineParameterTrend: (id, { parameter, bucket, processType }) => {
    calls.push(['trend', id, parameter, bucket, processType])
    const average = parameter === 'Gav' ? 1.25 : 92.4
    return { items: [{ hour: 8, day: 15, month: 12, average, minimum: average, maximum: average, samples: 1 }] }
  },
  machineOpCycleTime: (id, filters) => {
    calls.push(['cycle', id, filters])
    const minutes = filters.processType === 'ACTIVE_BALANCE' ? 1 : 2
    return {
      averageSeconds: minutes * 60 + (filters.workOrder ? 12 : 5),
      measuredSamples: 8,
      eligibleSamples: 10,
    }
  },
}
const server = await createServer({
  root: new URL('../Rotor_Monitor_Web', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1'),
  server: { middlewareMode: true, hmr: false }, appType: 'custom',
  plugins: [{ name: 'process-test-fixtures', enforce: 'pre', transform(code, id) {
    if (id.endsWith('/pages/WorkOrderYield.jsx')) return code + '\nexport { GroupYieldDialog }'
    if (id.endsWith('/hooks/useApiResource.js')) return 'export function useApiResource(loader) { return { data: globalThis.groupFixture ?? loader(), loading: false, error: "" } }'
    if (id.endsWith('/api/rotorApi.js')) return code.replace(/export const rotorApi = \{[\s\S]*?\n\}/, 'export const rotorApi = globalThis.processTestApi')
  } }],
})
try {
  const { RecentLogs } = await server.ssrLoadModule('/src/components/Dashboard.jsx')
  const activity = renderToStaticMarkup(React.createElement(RecentLogs, {
    rows: [{ eventId: 'test', serial: 'SN', output: 'PASS', mesStatus: 'WAITING_MES_UNLOCK', mesDeliveryId: 1 }],
  }))
  assert.ok(activity.includes('OUTPUT</th><th>PRODUCTION TYPE</th><th>MES STATUS</th>'))
  assert.ok(activity.includes('Waiting MES Unlock'))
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
    assert.ok(html.includes('OUTPUT</th><th>PRODUCTION TYPE</th><th>MES STATUS</th>'))
    assert.ok(html.includes(systemKey === 'balance' ? 'mes-delivery-badge--sent' : 'mes-delivery-badge--waiting_mes_unlock'))
    assert.match(html, /Today/); assert.match(html, /Last 7 days/); assert.match(html, /Last 30 days/)
    assert.ok(!html.includes('type="date"'), 'No new date input')
    assert.match(html, systemKey === 'balance' ? /BAL-WO/ : /INS-WO/)
    assert.match(html, systemKey === 'balance' ? /Latest Production/ : /Current Production/)
    const { processType } = systems[systemKey]
    const workOrder = systemKey === 'balance' ? 'BAL-WO' : 'INS-WO'
    assert.ok(Date.parse(dashboardPeriod.from) < Date.parse(dashboardPeriod.to))
    assert.deepEqual(calls, [
      ['dashboard', processType],
      ['results', processType],
      ['cycle', '001122334455', { ...dashboardPeriod, processType }],
      ['cycle', '001122334455', { processType, workOrder }],
    ])
    assert.match(html, systemKey === 'balance' ? /1m 05s/ : /2m 05s/)
    assert.match(html, systemKey === 'balance' ? /1m 12s/ : /2m 12s/)
    console.log(`PASS: ${systemKey} renders original dashboard and period controls with scoped requests and explicit current process`)
    recordProcess=systems[systemKey].processType
    const recordHtml=renderToStaticMarkup(React.createElement(RecordDetail,{eventId:'test',system:systems[systemKey],goBack(){}}))
    assert.match(recordHtml,systemKey==='balance'?/Balance Result Detail/:/Insert Result Detail/)
    assert.ok(html.includes('>Parameter</button>'))
    assert.ok(html.includes('>CALCULATE</button>'))
    assert.match(recordHtml, /Balance Planes/)
    assert.match(recordHtml, /Speed Range/)
    if (systemKey === 'magnet') {
      assert.ok(recordHtml.includes('Workpiece Weight (Cavity)</dt><dd>3</dd>'))
      assert.match(recordHtml, /127\.25/)
      assert.match(recordHtml, /2456/)
    }
    assert.doesNotMatch(recordHtml + html, /Vibration/i)
    assert.match(recordHtml,/Cycle Time/)
    console.log(`PASS: ${systemKey} result detail shows process-appropriate measurements`)
  }
  for (const systemKey of ['balance', 'magnet']) {
    const { GroupYieldDialog } = await server.ssrLoadModule('/src/pages/WorkOrderYield.jsx')
    for (const groupBy of ['gav', 'ang']) {
      globalThis.groupFixture = { state: 'AVAILABLE', groupCount: 2, totalTest: 4, passQty: 3, failQty: 0, testFailQty: 1,
        groups: [0, 12.5, null].map(value => ({ [groupBy]: value, totalTest: value === 0 ? 2 : 1,
          passQty: 1, failQty: 0, testFailQty: value === 0 ? 1 : 0 })) }
      const html = renderToStaticMarkup(React.createElement(GroupYieldDialog, {
        groupBy, title: systemKey === 'balance' ? 'Balance' : 'Insert', workOrder: 'TEST',
        processType: systems[systemKey].processType,
      }))
      delete globalThis.groupFixture
      assert.ok(html.includes(groupBy === 'ang' ? '>0\u00b0<' : '>0<'))
      assert.ok(html.includes(groupBy === 'ang' ? '>12.5\u00b0<' : '>12.5<'))
      assert.ok(html.includes(groupBy === 'ang' ? 'No Ang' : 'No Cavity'))
      assert.match(html, /50%.*<tfoot>.*75%/)
    }
    const path = '/' + systemKey + '/machine/001122334455'
    window.location.pathname = path
    for (const parameter of ['Gav', 'Ang']) {
      for (const days of [1, 7, 30]) {
        calls.length = 0
        window.history = { state: { rotorPage: { [path]: {
          'pages/MachineDetail.jsx:chartMode': 'parameter',
          'pages/MachineDetail.jsx:parameter': parameter,
          'pages/MachineDetail.jsx:days': days,
        } } } }
        const html = renderToStaticMarkup(React.createElement(MachineDetail, {
          machineId: '001122334455', systemKey, system: systems[systemKey], statusNow: Date.now(),
        }))
        assert.deepEqual(calls.filter(([type]) => type === 'trend'), [
          ['trend', '001122334455', parameter, days === 1 ? 'hour' : 'day', systems[systemKey].processType],
        ])
        const label = parameter === 'Gav' ? 'Workpiece Weight (Cavity)' : 'Balancing Angle (Ang)'
        assert.ok(html.includes(`aria-label="${label} trend"`))
        assert.ok(html.includes(days === 1 ? '08:00' : '15/12'))
        assert.ok(html.includes('Average ' + (parameter === 'Gav' ? 1.25 : 92.4).toLocaleString()))
      }
    }
  }
  console.log('PASS: Balance and Insert Gav and Ang render hourly and daily trends for all three periods')
} finally { await server.close(); delete globalThis.processTestApi }
