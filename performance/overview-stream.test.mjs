// Run: node --experimental-vm-modules --test performance/overview-stream.test.mjs
// Exercises the real hook with deterministic clocks and mocked React/transport boundaries.
import test from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import vm from 'node:vm'

const source = await readFile(new URL('../Rotor_Monitor_Web/src/hooks/useOverviewStream.js', import.meta.url), 'utf8')
async function harness({ connected = true, fetcher = async days => ({ period: { days }, value: 'http' }) } = {}) {
  let now = 100000, nextId = 0, state, effect, initialized = false
  const timers = new Map(), events = new Map(), handlers = new Map(), calls = [], requests = []
  const schedule = (fn, delay, interval = false) => {
    const id = ++nextId
    timers.set(id, { fn, at: now + delay, delay, interval })
    return id
  }
  const document = {
    visibilityState: 'visible',
    addEventListener: (name, fn) => events.set(name, fn),
    removeEventListener: name => events.delete(name),
  }
  const transport = {
    on: (name, fn) => handlers.set(name, fn),
    off: name => handlers.delete(name),
    invoke: async (...args) => { calls.push(args) },
  }
  const context = vm.createContext({
    document, AbortController,
    Date: class extends Date { static now() { return now } },
    Math: { random: () => 0 },
    window: {
      setTimeout: (fn, ms) => schedule(fn, ms), clearTimeout: id => timers.delete(id),
      setInterval: (fn, ms) => schedule(fn, ms, true), clearInterval: id => timers.delete(id),
    },
  })
  const react = new vm.SyntheticModule(['useState', 'useEffect'], function () {
    this.setExport('useState', initial => {
      if (!initialized) { state = initial; initialized = true }
      return [state, value => { state = typeof value === 'function' ? value(state) : value }]
    })
    this.setExport('useEffect', fn => { effect ??= fn })
  }, { context })
  const api = new vm.SyntheticModule(['rotorApi'], function () {
    this.setExport('rotorApi', { overview: (...args) => { requests.push(args); return fetcher(...args) } })
  }, { context })
  const module = new vm.SourceTextModule(source, { context })
  await module.link(name => name === 'react' ? react : api)
  await module.evaluate()
  const render = () => module.namespace.useOverviewStream(transport, connected, true, 1)
  render()
  const cleanup = effect()
  const flush = async () => { for (let i = 0; i < 8; i++) await Promise.resolve() }
  await flush()
  return {
    calls, requests, render, cleanup, handlers, timers,
    async advance(ms) {
      const end = now + ms
      while (true) {
        const next = [...timers].filter(([, timer]) => timer.at <= end).sort((a, b) => a[1].at - b[1].at)[0]
        if (!next) break
        const [id, timer] = next
        now = timer.at
        if (timer.interval) timer.at += timer.delay
        else timers.delete(id)
        timer.fn()
        await flush()
      }
      now = end
      await flush()
    },
    async emit(name, value) { handlers.get(name)?.(value); await flush() },
    async visibility(value) { document.visibilityState = value; events.get('visibilitychange')?.(); await flush() },
    flush,
  }
}
const snapshot = (value = 'push', time = '2026-10-17T00:00:00Z', days = 1) => ({
  days, version: value, generatedAt: time, data: { value, period: { days } },
})

test('healthy stream loads one HTTP snapshot then does not poll while push is healthy', async () => {
  const h = await harness()
  await h.emit('OverviewSnapshot', snapshot())
  for (let i = 0; i < 24; i++) {
    await h.advance(5000)
    await h.emit('OverviewChecked', { days: 1, version: 'push' })
  }
  assert.equal(h.requests.length, 1)
  assert.equal(h.render().live, true)
  h.cleanup()
})

test('hidden tabs stop after the initial snapshot; returning requests a push snapshot', async () => {
  const h = await harness()
  await h.visibility('hidden')
  await h.advance(120000)
  assert.equal(h.requests.length, 1)
  assert.equal(h.calls.at(-1)[0], 'UnsubscribeOverview')
  await h.visibility('visible')
  assert.equal(h.calls.at(-1)[0], 'SubscribeOverview')
  h.cleanup()
})

test('disconnected fallback is bounded and does not overlap requests', async () => {
  let resolve
  const h = await harness({ connected: false, fetcher: () => new Promise(done => { resolve = done }) })
  await h.advance(60000)
  assert.equal(h.requests.length, 1)
  resolve({ value: 'fallback' })
  await h.flush()
  assert.equal(h.render().data.value, 'fallback')
  assert.equal(h.render().live, false)
  h.cleanup()
})

test('silent publisher activates fallback despite an open SignalR connection', async () => {
  const h = await harness()
  await h.emit('OverviewSnapshot', snapshot())
  await h.advance(19000)
  assert.equal(h.requests.length, 1)
  await h.advance(1000)
  assert.equal(h.requests.length, 2)
  assert.equal(h.render().live, false)
  h.cleanup()
})

test('wrong-period and out-of-order snapshots cannot overwrite current data', async () => {
  const h = await harness()
  await h.emit('OverviewSnapshot', snapshot('current', '2026-10-17T01:00:00Z'))
  await h.emit('OverviewSnapshot', snapshot('old'))
  await h.emit('OverviewSnapshot', snapshot('other', '2026-10-17T02:00:00Z', 7))
  assert.equal(h.render().data.value, 'current')
  h.cleanup()
})

test('HTTP response arriving after a push cannot replace the newer snapshot', async () => {
  let resolve
  const h = await harness({ fetcher: () => new Promise(done => { resolve = done }) })
  await h.advance(8000)
  await h.emit('OverviewSnapshot', snapshot('new'))
  resolve({ value: 'old-http' })
  await h.flush()
  assert.equal(h.render().data.value, 'new')
  assert.equal(h.render().live, true)
  h.cleanup()
  assert.equal(h.handlers.size, 0)
  assert.equal(h.timers.size, 0)
})

test('returning to a hidden tab ignores its old HTTP request', async () => {
  let resolve
  const h = await harness({ fetcher: () => new Promise(done => { resolve = done }) })
  await h.advance(8000)
  await h.visibility('hidden')
  await h.visibility('visible')
  resolve({ value: 'obsolete-http' })
  await h.flush()
  assert.equal(h.render().data, null)
  h.cleanup()
})

test('a check for a missed version requests a fresh snapshot', async () => {
  const h = await harness()
  await h.emit('OverviewSnapshot', snapshot('v1'))
  const before = h.calls.length
  await h.emit('OverviewChecked', { days: 1, version: 'v2' })
  assert.equal(h.calls.length, before + 1)
  assert.equal(h.calls.at(-1)[0], 'SubscribeOverview')
  await h.emit('OverviewSnapshot', snapshot('v2', '2026-10-17T01:00:00Z'))
  assert.equal(h.render().data.value, 'v2')
  h.cleanup()
})
