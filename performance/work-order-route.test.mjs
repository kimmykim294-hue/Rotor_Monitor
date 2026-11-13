import test from 'node:test'
import assert from 'node:assert/strict'
import {readWorkOrderRoute,workOrderRoute} from '../Rotor_Monitor_Web/src/utils/workOrderRoute.js'

test('each process detail round-trips through its URL after a reload',()=>{
 for(const system of ['balance','magnet'])for(const process of ['balance','magnet']){
  const url=new URL(workOrderRoute(system,'36226014008',process),'http://localhost')
  assert.equal(url.pathname,`/${system}/query-wo`)
  assert.deepEqual(readWorkOrderRoute(url.search),{workOrder:'36226014008',process})
 }
})
test('summary/back and new searches retain WO while clearing selected detail',()=>{
 const url=new URL(workOrderRoute('magnet','NEW-WO'),'http://localhost')
 assert.deepEqual(readWorkOrderRoute(url.search),{workOrder:'NEW-WO',process:null})
 assert.equal(workOrderRoute('magnet',''),'/magnet/query-wo')
})
test('special characters in work order numbers are encoded without changing route state',()=>{
 const url=new URL(workOrderRoute('magnet','WO A&B/#','magnet'),'http://localhost')
 assert.deepEqual(readWorkOrderRoute(url.search),{workOrder:'WO A&B/#',process:'magnet'})
})
test('invalid detail selections and empty WO values do not create a broken detail view',()=>{
 assert.deepEqual(readWorkOrderRoute('?workOrder=WO&process=invalid'),{workOrder:'WO',process:null})
 assert.deepEqual(readWorkOrderRoute('?process=magnet'),{workOrder:'',process:null})
})
