import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { createServer } from '../Rotor_Monitor_Web/node_modules/vite/dist/node/index.js'

const require = createRequire(new URL('../Rotor_Monitor_Web/package.json', import.meta.url))
const React = require('react')
const { renderToStaticMarkup } = require('react-dom/server')
globalThis.window = { location: { protocol: 'http:', hostname: 'localhost' } }
const server = await createServer({ root: new URL('../Rotor_Monitor_Web', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1'),
  server: { middlewareMode: true, hmr: false }, appType: 'custom' })
try {
  const { WorkOrderGroups } = await server.ssrLoadModule('/src/components/WorkOrderGroups.jsx')
  const props = { machineStates: {}, statusNow: Date.now(), openMachine() {}, workOrder: {
    historyReady: true, groups: [
      { groupName: 'BALANCING', mesPassQty: 1000, mesSyncedAt: '2026-11-05T02:00:00Z', machines: [
        { machineId: 'MC1', machineName: 'MC-1', passQty: 100 }, { machineId: 'MC2', machineName: 'MC-2', passQty: 900 }] },
      { groupName: 'ASSY', mesPassQty: null, mesSyncError: 'MES unavailable', machines: [] },
      { groupName: '<script>bad()</script>', mesPassQty: 0, machines: [] },
    ],
  } }
  const html = renderToStaticMarkup(React.createElement(WorkOrderGroups, props))
  assert.equal((html.match(/<details/g) || []).length, 3)
  assert.match(html, /BALANCING/)
  assert.match(html, /1,000/)
  assert.match(html, /MC-1/)
  assert.match(html, /900/)
  assert.match(html, /Pending/)
  assert.match(html, /MES unavailable/)
  assert.ok(!html.includes('<script>bad'))
  assert.match(html, /Local PASS/)
  assert.ok(!html.includes('<details open'), 'Groups start collapsed without fetching')
  props.workOrder.historyReady = false
  assert.match(renderToStaticMarkup(React.createElement(WorkOrderGroups, props)), /Preparing historical group totals/)
  console.log('PASS: grouped component renders nested machines, MES/local labels, pending/zero/error states and escapes group names.')
} finally { await server.close() }
