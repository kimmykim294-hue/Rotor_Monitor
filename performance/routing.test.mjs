import test from 'node:test'
import assert from 'node:assert/strict'
import vm from 'node:vm'
import {readFile} from 'node:fs/promises'

const source=await readFile(new URL('../Rotor_Monitor_Web/src/useRoute.js',import.meta.url),'utf8')
async function harness(){
 const location={pathname:'/magnet/wo-yield',search:'?workOrder=A'}
 let changes=0
 const window={location,addEventListener(){},removeEventListener(){},dispatchEvent(){changes++},scrollTo(){},history:{pushState(state,_,path){const url=new URL(path,'http://localhost');location.pathname=url.pathname;location.search=url.search;this.state=state},replaceState(...args){this.pushState(...args)}}}
 const context=vm.createContext({window,Event})
 const react=new vm.SyntheticModule(['useSyncExternalStore'],function(){this.setExport('useSyncExternalStore',(_,read)=>read())},{context})
 const module=new vm.SourceTextModule(source,{context});await module.link(()=>react);await module.evaluate()
 return {...module.namespace,window,get changes(){return changes}}
}
test('same-page WO Yield links update the route',async()=>{
 const h=await harness();h.navigate('/magnet/wo-yield?workOrder=B')
 assert.equal(h.useRoute(),'/magnet/wo-yield?workOrder=B');assert.equal(h.changes,1)
 assert.equal(h.window.history.state.rotorFrom,'/magnet/wo-yield?workOrder=A')
 h.navigate('/magnet/wo-yield?workOrder=B');assert.equal(h.changes,1)
})
test('overview, machines, trace and issues retain their process', async () => {
  const { parseRoute } = await harness()
  for (const process of ['balance', 'magnet']) {
    for (const page of ['overview', 'machines', 'trace', 'issues']) {
      const route = parseRoute(`/${process}/${page}`)
      assert.equal(route.systemKey, process)
      assert.equal(route.page, page)
    }
  }
})

test('WO Yield and Retention use All Production for menu and legacy links', async () => {
  const { parseRoute, navigate, useRoute } = await harness()
  for (const prefix of ['', '/balance', '/magnet']) {
    for (const page of ['wo-yield', 'retention']) {
      const path = `${prefix}/${page}?workOrder=36226017896`
      navigate(path)
      assert.equal(useRoute(), path)
      const route = parseRoute(useRoute())
      assert.equal(route.page, page)
      assert.equal(route.systemKey, null)
    }
  }
})
