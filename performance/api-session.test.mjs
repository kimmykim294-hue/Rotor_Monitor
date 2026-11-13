import test from 'node:test'
import assert from 'node:assert/strict'
import vm from 'node:vm'
import {readFile} from 'node:fs/promises'
const source=await readFile(new URL('../Rotor_Monitor_Web/src/api/rotorApi.js',import.meta.url),'utf8')
async function harness(){
 let token='old',clears=0;const requests=[]
 const context=vm.createContext({window:{location:{protocol:'http:',hostname:'localhost'}},URLSearchParams,
  fetch:(_,options)=>new Promise(resolve=>requests.push({options,resolve}))})
 const auth=new vm.SyntheticModule(['auth'],function(){this.setExport('auth',{token:()=>token,clear:()=>{clears++;token=''}})},{context})
 const module=new vm.SourceTextModule(source,{context,initializeImportMeta(meta){meta.env={}}})
 await module.link(()=>auth);await module.evaluate()
 return {api:module.namespace.rotorApi,requests,setToken(value){token=value},get clears(){return clears}}
}
const unauthorized={status:401,ok:false,json:async()=>({error:'Unauthorized'})}
test('late 401 from an old session cannot log out a newer session',async()=>{
 const h=await harness();const response=h.api.me();h.setToken('new')
 assert.equal(h.requests[0].options.headers.Authorization,'Bearer old')
 h.requests[0].resolve(unauthorized);await assert.rejects(response,/Unauthorized/)
 assert.equal(h.clears,0)
})
test('401 for the current session still clears expired credentials',async()=>{
 const h=await harness();const response=h.api.me();h.requests[0].resolve(unauthorized)
 await assert.rejects(response,/Unauthorized/);assert.equal(h.clears,1)
})
test('MES authentication failure does not clear application login',async()=>{
 const h=await harness();const response=h.api.mesArchiveScope('WO');h.requests[0].resolve(unauthorized)
 await assert.rejects(response,/Unauthorized/);assert.equal(h.clears,0)
})
