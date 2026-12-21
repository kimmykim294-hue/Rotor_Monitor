import { keepMachineSlots } from '../Rotor_Monitor_Web/src/utils/machineSlots.js'
import test from 'node:test'
import assert from 'node:assert/strict'
import { readFile } from 'node:fs/promises'
import vm from 'node:vm'
import { startDurationRefresh } from '../Rotor_Monitor_Web/src/utils/durationRefresh.js'

test('directory starts requests and cleans up with browser timer receivers', async () => {
  const source = await readFile(new URL('../Rotor_Monitor_Web/src/hooks/useMachineDirectory.js', import.meta.url), 'utf8')
  let effects, state, calls = 0, timerId = 0
  const pending = new Map()
  const window = {
    setTimeout(fn) { assert.equal(this, window, 'Illegal invocation: setTimeout receiver'); pending.set(++timerId, fn); return timerId },
    clearTimeout(id) { assert.equal(this, window, 'Illegal invocation: clearTimeout receiver'); pending.delete(id) }
  }
  const document = { visibilityState: 'visible', addEventListener() {}, removeEventListener() {} }
  const context = vm.createContext({ window, document, setTimeout: window.setTimeout, clearTimeout: window.clearTimeout })
  const react = new vm.SyntheticModule(['useState', 'useEffect', 'useRef'], function () {
    this.setExport('useState', initial => { state = initial; return [state, value => { state = typeof value === 'function' ? value(state) : value }] })
    this.setExport('useEffect', fn => { effects.push(fn) })
    this.setExport('useRef', initial => ({ current: initial }))
  }, { context })
  const refresh = new vm.SyntheticModule(['startDurationRefresh'], function () { this.setExport('startDurationRefresh', startDurationRefresh) }, { context })
  const module = new vm.SourceTextModule(source, { context })
  const slots = new vm.SyntheticModule(['keepMachineSlots'], function () { this.setExport('keepMachineSlots', keepMachineSlots) }, { context })
  await module.link(name => name === 'react' ? react : name.endsWith('/machineSlots.js') ? slots : refresh)
  await module.evaluate()
  for (const processType of ['ACTIVE_BALANCE', 'AUTO_INSERT_MAGNET_RUBBER']) {
    effects = []
    module.namespace.useMachineDirectory(async ({ signal }) => { calls++; assert.equal(signal.aborted, false); return { items: [{ id: processType }] } }, [processType])
    const cleanups = effects.map(effect => effect()).filter(Boolean)
    for (let i = 0; i < 10; i++) await Promise.resolve()
    assert.equal(state.loading, false)
    assert.equal(state.data.items[0].id, processType)
    assert.equal(state.error, '')
    cleanups.reverse().forEach(cleanup => cleanup())
    assert.equal(pending.size, 0)
  }
  assert.equal(calls, 2)
})
