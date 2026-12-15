import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'

// Execute the actual hook with a small deterministic hook/timer harness; no network.
const source = readFileSync(new URL('../Rotor_Monitor_Web/src/hooks/useStatusStatistics.js', import.meta.url), 'utf8')
  .replace(/^import .*$/gm, '').replace('export function', 'function')
const slots = [], effects = [], requests = [], timers = new Map()
let cursor = 0, timerId = 0
const context = vm.createContext({
  AbortController,
  window: { setTimeout(fn) { timers.set(++timerId, fn); return timerId }, clearTimeout(id) { timers.delete(id) } },
  useState(initial) {
    const index = cursor++
    if (!(index in slots)) slots[index] = initial
    return [slots[index], value => { slots[index] = typeof value === 'function' ? value(slots[index]) : value }]
  },
  useEffect(fn, deps) {
    const index = cursor++
    const previous = effects[index]
    if (previous && deps.every((value, i) => Object.is(value, previous.deps[i]))) return
    previous?.cleanup?.()
    effects[index] = { deps, cleanup: fn() }
  },
  rotorApi: { statusStatistics(machineId, status, days, { signal }) {
    return new Promise((resolve, reject) => {
      requests.push({ machineId, status, days, signal, resolve, reject })
      // Intentionally allow late completion after abort to test stale-response guards.
    })
  } },
})
vm.runInContext(`${source}\nglobalThis.hook = useStatusStatistics`, context)
const render = (days = 1, machine = 'MC1', status = 'CALCULATE') => { cursor = 0; return context.hook(machine, days, status) }
const settle = async () => { await Promise.resolve(); await Promise.resolve(); await Promise.resolve() }

render()
assert.equal(requests.length, 1)
for (let i = 0; i < 50; i++) render() // Parent heartbeat/status rerenders.
assert.equal(requests.length, 1, 'Rerenders must not fetch again')
requests[0].resolve({ total: 1 })
await settle()
assert.equal(render().data.total, 1)
render(7)
assert.equal(requests[0].signal.aborted, true)
assert.equal(render(7).data, null, 'Do not label old data as the new period')
render(30)
assert.equal(requests[1].signal.aborted, true)
requests[2].resolve({ total: 30 })
await settle()
requests[1].resolve({ total: 7 })
await settle()
assert.equal(render(30).data.total, 30, 'Late response must not overwrite current period')
render(30).reload()
render(30)
assert.equal(requests.length, 4)
assert.equal(render(30).data.total, 30, 'Refresh keeps graph visible')
requests[3].reject(new Error('Network unavailable'))
await settle()
assert.equal(render(30).data.total, 30)
assert.match(render(30).error, /Network unavailable/)
render(30).reload()
render(30)
for (const callback of [...timers.values()]) callback()
assert.equal(requests[4].signal.aborted, true)
requests[4].reject(new Error('Aborted'))
await settle()
assert.match(render(30).error, /timed out/)
render(30, 'MC2')
assert.equal(render(30, 'MC2').data, null)
const oldStatusRequest = requests.at(-1)
render(30, 'MC2', 'ALARM')
assert.equal(oldStatusRequest.signal.aborted, true)
assert.equal(requests.at(-1).status, 'ALARM')
requests.at(-1).resolve({ total: 2 })
await settle()
oldStatusRequest.resolve({ total: 200 })
await settle()
assert.equal(render(30, 'MC2', 'ALARM').data.total, 2)
render(30, 'MC2', 'MAINTENANCE')
assert.equal(render(30, 'MC2', 'MAINTENANCE').data, null)
assert.equal(requests.at(-1).status, 'MAINTENANCE')
for (const effect of effects) effect?.cleanup?.() // Tab closed/unmounted.
assert.equal(requests.at(-1).signal.aborted, true)
assert.equal(timers.size, 0)
requests.at(-1).resolve({ total: 999 })
await settle()
assert.notEqual(slots[1].data?.total, 999)
const detail = readFileSync(new URL('../Rotor_Monitor_Web/src/pages/MachineDetail.jsx', import.meta.url), 'utf8')
assert.ok(!detail.includes('days, liveState?.lastHeartbeatAt]'))
assert.ok(!detail.includes('heartbeat={liveState?.lastHeartbeatAt}'))
assert.ok(detail.includes("['calculate', 'alarm', 'maintenance'].includes(chartMode) ? <StatusStatistics processType={system.processType}"))
console.log('Passed: no heartbeat refetch, lazy mount guard, period isolation, abort, late-response protection, refresh stability, network failure, timeout and unmount cleanup.')
