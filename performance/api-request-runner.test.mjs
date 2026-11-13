import test from 'node:test'
import assert from 'node:assert/strict'
import {createApiRequestRunner} from '../Rotor_Monitor_Web/src/utils/apiRequestRunner.js'

const flush=async()=>{for(let i=0;i<12;i++)await Promise.resolve()}
function fixture(){
 const pending=[],values=[],errors=[]
 const runner=createApiRequestRunner({load:options=>new Promise((resolve,reject)=>pending.push({resolve,reject,signal:options.signal})),onData:data=>values.push(data),onError:error=>errors.push(error)})
 return {runner,pending,values,errors}
}
test('overlapping reloads queue exactly one trailing request without starving results',async()=>{
 const h=fixture();const first=h.runner.reload()
 h.runner.reload();h.runner.reload();assert.equal(h.pending.length,1)
 h.pending[0].resolve('first');await flush()
 assert.deepEqual(h.values,['first']);assert.equal(h.pending.length,2)
 h.pending[1].resolve('latest');await first
 assert.deepEqual(h.values,['first','latest']);h.runner.dispose()
})
test('disposing a resource aborts and ignores old reload results',async()=>{
 const old=fixture(),current=fixture();const request=old.runner.reload();old.runner.reload();old.runner.dispose()
 assert.equal(old.pending[0].signal.aborted,true)
 current.runner.reload();current.pending[0].resolve('current');old.pending[0].resolve('old');await request;await flush()
 assert.deepEqual(old.values,[]);assert.equal(old.pending.length,1);assert.deepEqual(current.values,['current']);current.runner.dispose()
})
test('failure preserves the delivered result and queued refresh recovers',async()=>{
 const h=fixture();const p=h.runner.reload();h.runner.reload();h.pending[0].reject(new Error('network'));await flush()
 assert.deepEqual(h.errors,['network']);h.pending[1].resolve('recovered');await p
 assert.deepEqual(h.values,['recovered']);h.runner.dispose()
})
test('request timeout aborts fetch and reports an actionable error',async()=>{
 let abortTimer,signal
 const values=[],errors=[]
 const runner=createApiRequestRunner({timers:{setTimeout:fn=>{abortTimer=fn;return 1},clearTimeout(){}},
  load:options=>{signal=options.signal;return new Promise((_,reject)=>signal.addEventListener('abort',()=>reject(new Error('aborted'))))},
  onData:value=>values.push(value),onError:error=>errors.push(error)})
 const p=runner.reload();abortTimer();await p
 assert.equal(signal.aborted,true);assert.equal(values.length,0);assert.match(errors[0],/timed out/);runner.dispose()
})
