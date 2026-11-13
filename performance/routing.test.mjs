import test from 'node:test'
import assert from 'node:assert/strict'
import vm from 'node:vm'
import {readFile} from 'node:fs/promises'

const source=await readFile(new URL('../Rotor_Monitor_Web/src/useRoute.js',import.meta.url),'utf8')
async function harness(){
 const location={pathname:'/magnet/query-wo',search:'?workOrder=A'}
 let changes=0
 const window={location,addEventListener(){},removeEventListener(){},dispatchEvent(){changes++},scrollTo(){},history:{pushState(state,_,path){const url=new URL(path,'http://localhost');location.pathname=url.pathname;location.search=url.search;this.state=state},replaceState(...args){this.pushState(...args)}}}
 const context=vm.createContext({window,Event})
 const react=new vm.SyntheticModule(['useSyncExternalStore'],function(){this.setExport('useSyncExternalStore',(_,read)=>read())},{context})
 const module=new vm.SourceTextModule(source,{context});await module.link(()=>react);await module.evaluate()
 return {...module.namespace,window,get changes(){return changes}}
}
test('same-page WO links update the route and retain the selected process',async()=>{
 const h=await harness();h.navigate('/magnet/query-wo?workOrder=B')
 assert.equal(h.useRoute(),'/magnet/query-wo?workOrder=B');assert.equal(h.changes,1)
 assert.equal(h.window.history.state.rotorFrom,'/magnet/query-wo?workOrder=A')
 h.navigate('/magnet/query-wo?workOrder=B');assert.equal(h.changes,1)
})
test('both processes support all applicable pages, including retention and issues',async()=>{
 const h=await harness()
 for(const process of ['balance','magnet'])for(const page of ['overview','machines','query-wo','trace','issues','retention']){
  const route=h.parseRoute(`/${process}/${page}?workOrder=WO1`)
  assert.equal(route.systemKey,process);assert.equal(route.page,page)
 }
})
