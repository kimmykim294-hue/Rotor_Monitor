import test from 'node:test'
import assert from 'node:assert/strict'
import {readFile} from 'node:fs/promises'
import vm from 'node:vm'
import {createApiRequestRunner} from '../Rotor_Monitor_Web/src/utils/apiRequestRunner.js'

const source=await readFile(new URL('../Rotor_Monitor_Web/src/hooks/useApiResource.js',import.meta.url),'utf8')
const flush=async()=>{for(let i=0;i<12;i++)await Promise.resolve()}
async function harness(){
 const slots=[],effects=[],requests=[];let cursor=0,pendingEffects=[]
 const context=vm.createContext({JSON})
 const react=new vm.SyntheticModule(['useState','useRef','useCallback','useEffect'],function(){
  this.setExport('useState',initial=>{const i=cursor++;slots[i]??={value:initial};return [slots[i].value,value=>{slots[i].value=typeof value==='function'?value(slots[i].value):value}]})
  this.setExport('useRef',initial=>{const i=cursor++;slots[i]??={current:initial};return slots[i]})
  this.setExport('useCallback',fn=>{cursor++;return fn})
  this.setExport('useEffect',(fn,deps)=>{const i=cursor++;const old=effects[i];if(!deps||!old||deps.some((value,j)=>!Object.is(value,old.deps[j]))){pendingEffects.push(()=>{old?.cleanup?.();effects[i]={deps,cleanup:fn()}})}})
 },{context})
 const runner=new vm.SyntheticModule(['createApiRequestRunner'],function(){this.setExport('createApiRequestRunner',createApiRequestRunner)},{context})
 const module=new vm.SourceTextModule(source,{context});await module.link(name=>name==='react'?react:runner);await module.evaluate()
 const render=(key='A',revision=0)=>{
  cursor=0;pendingEffects=[]
  const resource=module.namespace.useApiResource(options=>new Promise((resolve,reject)=>requests.push({key,signal:options.signal,resolve,reject})),[key],revision)
  for(const effect of pendingEffects)effect()
  return resource
 }
 const dispose=()=>{for(const effect of effects)effect?.cleanup?.()}
 return {render,requests,dispose}
}
test('changing filters aborts the previous fetch and ignores its late response',async()=>{
 const h=await harness();h.render('A');h.render('B')
 assert.equal(h.requests[0].signal.aborted,true)
 h.requests[1].resolve('B');h.requests[0].resolve('A');await flush()
 assert.equal(h.render('B').data,'B');h.dispose()
})
test('refresh events coalesce and deliver slow responses instead of discarding them',async()=>{
 const h=await harness();h.render('A');h.render('A',1);h.render('A',2)
 assert.equal(h.requests.length,1)
 h.requests[0].resolve('first');await flush();assert.equal(h.requests.length,2)
 assert.equal(h.render('A',2).data,'first')
 h.requests[1].resolve('latest');await flush();assert.equal(h.render('A',2).data,'latest');h.dispose()
})
test('changing query and revision together loads once; reload resolves after fresh data',async()=>{
 const h=await harness();h.render('A');h.requests[0].resolve('A');await flush();h.render('B',1)
 assert.equal(h.requests.length,2);h.requests[1].resolve('B');await flush();assert.equal(h.requests.length,2)
 const result=h.render('B',1);const reload=result.reload();h.requests[2].resolve('manual');await reload
 assert.equal(h.render('B',1).data,'manual');h.dispose()
})
