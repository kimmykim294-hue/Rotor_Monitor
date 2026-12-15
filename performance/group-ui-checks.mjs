import assert from 'node:assert/strict'
import { readFileSync } from 'node:fs'
import vm from 'node:vm'
import {startDurationRefresh} from '../Rotor_Monitor_Web/src/utils/durationRefresh.js'

const source = readFileSync(new URL('../Rotor_Monitor_Web/src/hooks/useMachineDirectory.js', import.meta.url), 'utf8')
  .replace(/^import .*$/gm, '').replace('export function', 'function')
const slots = [], effects = [], requests = [], timers = new Map(), listeners = new Set()
let cursor = 0, timerId = 0
const document = { visibilityState: 'visible', addEventListener: (_, fn) => listeners.add(fn), removeEventListener: (_, fn) => listeners.delete(fn) }
const context = vm.createContext({
  AbortController, document, startDurationRefresh,
  setTimeout(fn, delay) { assert.ok([15000,30000].includes(delay)); timers.set(++timerId, fn); return timerId },
  clearTimeout(id) { timers.delete(id) },
  useRef(initial) {
    const index = cursor++
    return slots[index] ??= { current: initial }
  },
  useState(initial) {
    const index = cursor++
    if (!(index in slots)) slots[index] = initial
    return [slots[index], value => { slots[index] = typeof value === 'function' ? value(slots[index]) : value }]
  },
  useEffect(fn, deps) {
    const index = cursor++, previous = effects[index]
    if (previous && deps.every((value, i) => Object.is(value, previous.deps[i]))) return
    previous?.cleanup?.(); effects[index] = { deps, cleanup: fn() }
  },
})
context.window = context
vm.runInContext(`${source}\nglobalThis.hook = useMachineDirectory`, context)
const render = (page = 1, changes = null) => {
  cursor = 0
  return context.hook(options => new Promise((resolve, reject) => requests.push({ ...options, page, resolve, reject })), [page], 0, changes, true)
}
const settle = async () => { await Promise.resolve(); await Promise.resolve(); await Promise.resolve() }
render()
for (let i = 0; i < 50; i++) render()
for (const fn of listeners) fn()
assert.equal(requests.length, 1, 'Rerenders/visibility must not overlap in-flight request')
requests[0].resolve({ page: 1 }); await settle()
assert.equal(timers.size, 1)
document.visibilityState = 'hidden'
for (const [id, fn] of [...timers]) { timers.delete(id); fn() }
assert.equal(requests.length, 1, 'Hidden tabs do not poll')
document.visibilityState = 'visible'
for (const fn of listeners) fn()
assert.equal(requests.length, 2)
render(2)
assert.equal(requests[1].signal.aborted, true, 'Page changes abort old fetch')
requests[2].resolve({ page: 2, items: [{ machineId: 'MC1' }] }); await settle()
requests[1].resolve({ page: 1 }); await settle()
assert.equal(render(2).data.page, 2, 'Late response cannot replace new page')
for (const [id, fn] of [...timers]) { timers.delete(id); fn() }
requests[3].reject(new Error('Temporary outage')); await settle()
assert.equal(render(2).data.page, 2, 'Retain displayed quantities on network outage')
assert.equal(render(2).error, 'Temporary outage')
assert.equal(timers.size, 1, 'One retry timer only')
render(2, { machines: ['MC2'] })
assert.equal(requests.length, 4, 'Unrelated machine results do not refresh the visible page')
const matching = { machines: ['MC1'] }
render(2, matching)
render(2, matching)
assert.equal(requests.length, 5, 'A visible machine result triggers one refresh')
requests[4].resolve({ page: 2, items: [{ machineId: 'MC1' }] })
await settle()
assert.equal([...timers.values()].length, 1)
render(2, { machines: [], directoryChanged: true })
assert.equal(requests.length, 6, 'Status changes can alter page membership')
for (const effect of effects) effect?.cleanup?.()
assert.equal(timers.size, 0)
assert.equal(listeners.size, 0)
assert.equal(listeners.size, 0)
console.log('PASS: directory polling has no overlapping requests, pauses when hidden, aborts on navigation and rejects stale responses.')
