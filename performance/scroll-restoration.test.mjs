import test from 'node:test'
import assert from 'node:assert/strict'
import { installScrollRestoration } from '../Rotor_Monitor_Web/src/utils/scrollRestoration.js'

test('Back restores saved scroll after async content grows and user input cancels restoration', () => {
 const listeners = new Map(), frames = [], timers = new Map(), positions = []
 let resized, disconnected = false
 const window = {
  scrollX: 0, scrollY: 320,
  history: { state: {}, replaceState(value) { this.state = value } },
  addEventListener(event, callback) { listeners.set(event, callback) },
  removeEventListener(event, callback) { if (listeners.get(event) === callback) listeners.delete(event) },
  requestAnimationFrame(callback) { frames.push(callback) },
  setTimeout(callback) { timers.set(1, callback); return 1 }, clearTimeout(id) { timers.delete(id) },
  scrollTo(x, y) { positions.push([x, y]) },
  ResizeObserver: class { constructor(callback) { resized = callback } observe() {} disconnect() { disconnected = true } }
 }
 installScrollRestoration(window, { body: {} })
 listeners.get('scroll')()
 assert.equal(window.history.state.rotorScroll.y, 320)
 listeners.get('popstate')()
 frames.shift()(); resized()
 assert.deepEqual(positions, [[0, 320], [0, 320]])
 listeners.get('wheel')()
 resized()
 assert.equal(positions.length, 2)
 assert.equal(disconnected, true)
 assert.equal(timers.size, 0)
})
