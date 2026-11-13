import test from 'node:test'
import assert from 'node:assert/strict'
import { startDurationRefresh } from '../Rotor_Monitor_Web/src/utils/durationRefresh.js'

function harness(load) {
 let now=0,id=0,listener
 const pending=new Map(), data=[], errors=[], signals=[]
 const document={visibilityState:'visible',addEventListener:(_,fn)=>listener=fn,removeEventListener:()=>listener=null}
 const timers={setTimeout(fn,ms){pending.set(++id,{fn,at:now+ms});return id},clearTimeout(id){pending.delete(id)}}
 const flush=async()=>{for(let i=0;i<10;i++)await Promise.resolve()}
 const stop=startDurationRefresh({document,timers,load:signal=>{signals.push(signal);return load(signal)},onData:value=>data.push(value),onError:value=>errors.push(value)})
 return {data,errors,signals,stop,pending,flush,
  async visibility(value){document.visibilityState=value;listener?.();await flush()},
  async advance(ms){const end=now+ms;while(true){const entry=[...pending].filter(([,v])=>v.at<=end).sort((a,b)=>a[1].at-b[1].at)[0];if(!entry)break;now=entry[1].at;pending.delete(entry[0]);entry[1].fn();await flush()}now=end;await flush()}}
}

test('refreshes only after completion plus 30 seconds; cleanup stops refresh',async()=>{
 const h=harness(async()=>({total:5}));await h.flush()
 assert.equal(h.signals.length,1);await h.advance(29999);assert.equal(h.signals.length,1)
 await h.advance(1);assert.equal(h.signals.length,2)
 h.stop();await h.advance(60000);assert.equal(h.signals.length,2);assert.equal(h.pending.size,0)
})
test('hidden tabs abort requests and ignore late responses; returning loads once',async()=>{
 const done=[];const h=harness(()=>new Promise(resolve=>done.push(resolve)))
 await h.visibility('hidden');assert.equal(h.signals[0].aborted,true)
 done[0]({old:true});await h.flush();assert.equal(h.data.length,0)
 await h.advance(60000);assert.equal(h.signals.length,1)
 await h.visibility('visible');assert.equal(h.signals.length,2)
 done[1]({fresh:true});await h.flush();assert.equal(h.data[0].fresh,true);h.stop()
})
test('slow requests never overlap and timeout retries recover',async()=>{
 let calls=0
 const h=harness(signal=>++calls===1?new Promise((_,reject)=>signal.addEventListener('abort',()=>reject(new Error('abort')))):Promise.resolve({ok:true}))
 await h.advance(14999);assert.equal(calls,1)
 await h.advance(1);assert.equal(h.errors.length,1)
 await h.advance(30000);assert.equal(calls,2);assert.equal(h.data[0].ok,true);h.stop()
})
test('stopping a page ignores its late response',async()=>{
 let done;const h=harness(()=>new Promise(resolve=>done=resolve));h.stop()
 done({oldPage:true});await h.flush();assert.equal(h.data.length,0);assert.equal(h.pending.size,0)
})
test('failure retries while preserving previously delivered data',async()=>{
 let calls=0;const h=harness(async()=>{if(++calls===2)throw new Error('unavailable');return {calls}})
 await h.flush();await h.advance(30000);assert.equal(h.data.length,1);assert.equal(h.errors[0],'unavailable')
 await h.advance(30000);assert.equal(h.data.at(-1).calls,3);h.stop()
})
