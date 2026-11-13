import assert from 'node:assert/strict'
import {createRequire} from 'node:module'
import {createServer} from '../Rotor_Monitor_Web/node_modules/vite/dist/node/index.js'
const require=createRequire(new URL('../Rotor_Monitor_Web/package.json',import.meta.url))
const React=require('react'),{renderToStaticMarkup}=require('react-dom/server')
globalThis.window={location:{protocol:'http:',hostname:'localhost',search:'?workOrder=WO&process=balance'}}
globalThis.quantityFixture={}
globalThis.quantityApi={
 workOrder:()=>globalThis.quantityFixture,
 workOrderResults:()=>null,
}
const server=await createServer({root:new URL('../Rotor_Monitor_Web',import.meta.url).pathname.replace(/^\/([A-Za-z]:)/,'$1'),server:{middlewareMode:true,hmr:false},appType:'custom',plugins:[{name:'quantity-fixture',enforce:'pre',transform(code,id){
 if(id.endsWith('/hooks/useApiResource.js'))return 'export function useApiResource(loader){return {data:loader({}),loading:false,error:"",reload(){}}}'
 if(id.endsWith('/api/rotorApi.js'))return code.replace(/export const rotorApi = \{[\s\S]*?\n\}/,'export const rotorApi = globalThis.quantityApi')
}}]})
try{
 const {default:Page}=await server.ssrLoadModule('/src/pages/QueryWorkOrder.jsx')
 const {systems}=await server.ssrLoadModule('/src/data/dashboardData.js')
 const render=(overrides,process='balance')=>{
  window.location.search=`?workOrder=WO&process=${process}`
  globalThis.quantityFixture={workOrder:'WO',model:'MODEL',status:'ACTIVE',targetQty:1070,actualQty:38,currentPassQty:40,currentFailQty:0,passAttemptQty:40,failAttemptQty:0,remainingQty:1032,progressPercent:3.55,mesPassQty:38,mesSyncedAt:'2026-11-13T03:00:00Z',mesGroupName:'BAL-GROUP',machines:[],machineDetails:[],shifts:[],...overrides}
  return renderToStaticMarkup(React.createElement(Page,{system:systems[process],revisions:{}}))
 }
 const html=render({})
 assert.match(html,/Balance Work Order Details/)
 assert.match(render({},'magnet'),/Insert Work Order Details/)
 assert.match(html,/MES output/);assert.match(html,/Local Result Summary/);assert.match(html,/Local latest PASS/)
 assert.match(html,/Last MES sync/);assert.match(html,/BAL-GROUP/);assert.match(html,/Target minus MES output/)
 assert.match(html,/38<small>pcs/);assert.match(html,/40<\/strong>/)
 assert.ok(!html.includes('Unique serials whose latest result is PASS'))
 const zero=render({mesPassQty:0,actualQty:0})
 assert.match(zero,/MES output/);assert.ok(!zero.includes('MES quantity unavailable'))
 const local=render({mesPassQty:null,mesSyncedAt:null,actualQty:40})
 assert.match(local,/Local PASS output/);assert.match(local,/MES quantity unavailable/);assert.match(local,/Target minus Local PASS/)
 const failed=render({mesSyncError:'MES connection failed.'})
 assert.match(failed,/showing the last synced MES quantity/);assert.match(failed,/MES connection failed/)
 console.log('PASS: MES 38 vs Local 40 labels, sync/group context, MES zero, Local fallback and failed-sync retained quantity are explicit.')
}finally{await server.close();delete globalThis.quantityFixture;delete globalThis.quantityApi}
