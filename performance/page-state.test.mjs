import test from 'node:test'
import assert from 'node:assert/strict'
import vm from 'node:vm'
import { readFile } from 'node:fs/promises'

test('filters, pagination and drafts survive remount and preserve the history entry', async () => {
 const window = { location: { pathname: '/balance/machines', search: '?search=H16&page=3' }, history: {
  state: { rotorFrom: '/balance/overview', rotorScroll: { x: 0, y: 500 } },
  replaceState(state, _, url) { this.state = state; const parsed = new URL(url, 'http://localhost'); window.location.search = parsed.search }
 } }
 const context = vm.createContext({ window, URLSearchParams })
 const react = new vm.SyntheticModule(['useState'], function () { this.setExport('useState', value => [typeof value === 'function' ? value() : value, () => {}]) }, { context })
 const module = new vm.SourceTextModule(await readFile(new URL('../Rotor_Monitor_Web/src/hooks/usePageState.js', import.meta.url), 'utf8'), { context })
 await module.link(() => react); await module.evaluate()
 const hook = module.namespace.usePageState
 const [search, setSearch] = hook('search', '', 'search')
 assert.equal(search, 'H16')
 assert.equal(hook('page', 1, 'page', x => Number.isInteger(x) && x >= 1)[0], 3)
 setSearch('H17'); hook('page', 1, 'page')[1](2)
 hook('draft', '')[1]('unfinished search')
 assert.equal(hook('search', '', 'search')[0], 'H17')
 assert.equal(hook('draft', '')[0], 'unfinished search')
 assert.equal(window.history.state.rotorScroll.y, 500)
 assert.equal(window.history.state.rotorFrom, '/balance/overview')
 const original = structuredClone(window.history.state)
 window.history.state = {}; window.location.search = ''
 assert.equal(hook('search', '', 'search')[0], '')
 window.history.state = original
 assert.equal(hook('page', 1, 'page')[0], 2)
 window.history.state = {}; window.location.search = '?page=-4'
 assert.equal(hook('page', 1, 'page', x => Number.isInteger(x) && x >= 1)[0], 1)
})
