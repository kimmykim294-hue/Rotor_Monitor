import assert from 'node:assert/strict'
import { createRequire } from 'node:module'
import { createServer } from '../Rotor_Monitor_Web/node_modules/vite/dist/node/index.js'

const require = createRequire(new URL('../Rotor_Monitor_Web/package.json', import.meta.url))
const React = require('react')
const { renderToStaticMarkup } = require('react-dom/server')
globalThis.window = { location: { protocol: 'http:', hostname: 'localhost' } }
const server = await createServer({ root: new URL('../Rotor_Monitor_Web', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1'), server: { middlewareMode: true, hmr: false }, appType: 'custom' })
try {
  const { LatestMachineStatus } = await server.ssrLoadModule('/src/pages/Overview.jsx')
  const html = renderToStaticMarkup(React.createElement(LatestMachineStatus, { openMachine() {}, openAllMachines() {} }))
  assert.match(html, /Machine Status Duration/)
  for (const label of ['Needs attention','Latest status','Machine name','Lowest availability','Online','Idle','Alarm','Offline','Maintenance','CALCULATE','No data']) assert.ok(html.includes(label))
  assert.match(html, /AUTO/)
  assert.match(html, /30s/)
  assert.match(html, /Updated/)
  assert.match(html, /Loading machine durations/)
  assert.ok(!html.includes('SNAPSHOT') && !html.includes('RPM'))
  assert.match(html, /disabled=""[^>]*>Previous/)
  assert.match(html, /disabled=""[^>]*>Next/)
  const { MachineDurationPanel } = await server.ssrLoadModule('/src/components/MachineStatusDuration.jsx')
  const props = { days: 1, view: 'attention', page: 0, onView() {}, onPage() {}, openMachine() {}, openAllMachines() {} }
  const fixture = items => ({ from: '2026-11-13T00:00:00Z', to: '2026-11-13T01:00:00Z', total: 41, items })
  const empty = renderToStaticMarkup(React.createElement(MachineDurationPanel, { ...props, data: fixture([{ id: 'a', name: 'MC-1', knownSeconds: 0, availability: null, values: { UNKNOWN: 3600 } }]) }))
  assert.match(empty, /No recorded history/)
  assert.ok(!/>0(?:\.0)?%</.test(empty))
  const mixed = renderToStaticMarkup(React.createElement(MachineDurationPanel, { ...props, data: fixture([{ id: 'a', name: 'MC-1', knownSeconds: 3600, availability: .5, values: { RUN: 1800, ERROR: 1800 } }]) }))
  assert.match(mixed, /50.0%/)
  assert.match(mixed, /30m/)
  assert.ok(!mixed.includes('No recorded history'))
  console.log('PASS: duration loading, refresh, pagination, mixed states and missing history render correctly.')
} finally { await server.close() }
