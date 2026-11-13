import test from 'node:test'
import assert from 'node:assert/strict'
import {latestMachineState} from '../Rotor_Monitor_Web/src/utils/latestMachineState.js'
const state=time=>({lastHeartbeatAt:time})
test('older event never overrides a fresh API snapshot',()=>assert.equal(latestMachineState(state('2026-11-12T10:02:00Z'),state('2026-11-12T10:00:00Z')),null))
test('newer and equal events are accepted',()=>{const event=state('2026-11-12T10:02:00Z');assert.equal(latestMachineState(state('2026-11-12T10:00:00Z'),event),event);assert.equal(latestMachineState(event,event),event)})
test('invalid event is ignored and valid event fills missing snapshot',()=>{assert.equal(latestMachineState({},state('bad')),null);const event=state('2026-11-12T10:00:00Z');assert.equal(latestMachineState({},event),event);assert.equal(latestMachineState({},null),null)})
