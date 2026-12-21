let mock="localStorage.setItem('rotor-monitor.auth.session',JSON.stringify({username:'fixture',token:'fixture',thumbnailPhoto:'x'}))\n      window.fetch=async url=>{\n        const path=new URL(typeof url==='string'?url:url.url,location.href).pathname\n        if(path.includes('/hubs/'))return new Response(null,{status:503})\n        return Response.json(path.includes('/auth/me')?{roles:['admin']}:path.includes('mes-delivery-queue')?{items:[],pagination:{page:1,pageSize:10,totalItems:0,totalPages:0}}:path.includes('/system/jobs')?{generatedAt:new Date(),jobs:[],queues:[]}:{ids:[],count:0})\n      }"
// Node 24, Chromium. The static fixture never contacts a plant API.
import {createServer} from 'node:http'
import {spawn} from 'node:child_process'
import {readFileSync,mkdtempSync,appendFileSync,existsSync} from 'node:fs'
import {resolve,join} from 'node:path'
import {tmpdir} from 'node:os'
import {setTimeout as sleep} from 'node:timers/promises'
const checkRoutes=process.argv.includes('--routes')
if(checkRoutes) mock+=`
;const originalFetch=window.fetch
window.fetch=async (url,options)=>{
 const path=new URL(url,location.href).pathname
 const at=new Date().toISOString()
 const row={receivedAt:at,updatedAt:at,workOrder:'WO-01',partNo:'P2',resultId:1,state:'QUEUED',process:'ACTIVE_BALANCE',result:'PASS'}
 if(path.endsWith('/mes-delivery-queue')||path.endsWith('/mes-delivery-failures'))
   return Response.json({items:[row],pagination:{page:1,pageSize:10,totalItems:1,totalPages:1}})
 if(path.endsWith('/api/mes/routes'))return Response.json({items:[{...row,createdAt:at,groups:'ROTOR1',status:'Verified'}]})
 if(path.endsWith('/summary'))window.summaryReads=(window.summaryReads||0)+1
 if(path.endsWith('/summary'))return Response.json([{part:'P2',process:row.process,sent:952,queued:394,waiting:0,failed:0,other:0}])
 if(path.startsWith('/api/mes/routes/'))return Response.json({
   plans:[{id:1,part:'P2',process:1,line:'A',target:3700,groups:'ROTOR1'}],
   items:[{id:1,planId:1,kind:path.endsWith('/history')?'PROFILE_SAVED':'YIELD_CHECK',at,status:1,group:'ROTOR1',station:'S1',details:JSON.stringify({reason:'INCREASED'})}]})
 return originalFetch(url,options)
}`
const root=resolve(process.argv[2] || '.tmp/review-web')

const server=createServer((req,res)=>{
  try {
    const asset=/^\/assets\/[\w.-]+$/.test(req.url)
    const name=asset?req.url.slice(1):'index.html'
    res.setHeader('content-type',name.endsWith('.js')?'application/javascript':name.endsWith('.css')?'text/css':'text/html')
    res.setHeader('Content-Security-Policy',"connect-src 'self'")
    const file=readFileSync(join(root,name))
    res.end(asset?file:file.toString().replace('<head>','<head><script>'+mock+'</script>'))
  } catch {res.writeHead(404).end()}
})
await new Promise(done=>server.listen(0,'127.0.0.1',done))
const origin='http://127.0.0.1:'+server.address().port
const soak=process.argv.includes('--soak-72h')
const smoke=process.argv.includes('--check-resume')
const log=resolve('.tmp/browser-soak-'+process.pid+'-'+Date.now()+'.jsonl')
let activeSeconds=0,gaps=0,restarts=0,failures=0,lastHeap
let simulated=false
let lastTick=Date.now(),pendingSeconds=0
function tick(now=Date.now()){
  const delta=(now-lastTick)/1000
  lastTick=now
  if(delta>3||delta<0){
    gaps++
    report({stage:'RESUMED',gapSeconds:delta})
  }else pendingSeconds+=Math.min(delta,1)
}
function report(values){
  const record=JSON.stringify({at:new Date().toISOString(),pid:process.pid,activeSeconds,gaps,restarts,heapMiB:lastHeap,...values})
  if(soak)appendFileSync(log,record+'\n')
  console.log(record)
}
async function session(){
const profile=mkdtempSync(join(tmpdir(),'rotor-browser-'))
const browser=spawn(process.env.CHROME_BIN || 'C:/Program Files/Google/Chrome/Application/chrome.exe',
 ['--headless=new','--disable-background-timer-throttling','--disable-renderer-backgrounding','--disable-background-networking','--no-first-run','--disable-sync','--remote-debugging-port=0','--user-data-dir='+profile,'about:blank'],{windowsHide:true,stdio:'ignore'})
const tabs=[]
try {
  let port
  for(let n=0;n<80&&!port;n++){
    await sleep(250)
    try{port=Number(readFileSync(join(profile,'DevToolsActivePort'),'utf8').split('\n')[0])}catch{}
  }
  if(!port)throw Error('No local browser debug port')
  async function tab(){
    const info=await (await fetch('http://127.0.0.1:'+port+'/json/new?about:blank',{method:'PUT',signal:AbortSignal.timeout(12000)})).json()
    const ws=new WebSocket(info.webSocketDebuggerUrl)
    await new Promise((done,fail)=>{
      const t=setTimeout(()=>{ws.close();fail(Error('Socket timeout'))},12000)
      ws.onopen=()=>{clearTimeout(t);done()}
      ws.onerror=()=>{clearTimeout(t);fail(Error('Socket connection failed'))}
    })
    let id=0
    const pending=new Map()
    ws.onmessage=e=>{const m=JSON.parse(e.data);pending.get(m.id)?.(m);pending.delete(m.id)}
    const call=(method,params={})=>new Promise((ok,fail)=>{
      const timer=setTimeout(()=>fail(Error(method + " socket " + ws.readyState)),12000)
      pending.set(++id,m=>{clearTimeout(timer);m.error?fail(Error(m.error.message)):ok(m.result)})
      ws.send(JSON.stringify({id,method,params}))
    })
    tabs.push({call,ws})
    await call('Page.enable')
    console.log('connected',tabs.length)
    await call('Page.navigate',{url:origin+'/system-jobs'})
    const run=async expression=>(await call('Runtime.evaluate',{expression,returnByValue:true})).result.value
    for(let n=0;n<80;n++){
      await sleep(250)
      if(await run("!!document.querySelector('.sj-actions')"))break
    }
    if(!await run("!!document.querySelector('.sj-actions')"))throw Error(await run('document.body.innerText.slice(0,160)'))
    await run("document.querySelectorAll('.sj-actions button')[3].click()")
    for(let n=0;n<30&&!await run("!!document.querySelector('.sj-sort')");n++)await sleep(100)
    if(!await run("!!document.querySelector('.sj-sort')"))throw Error('Queue missing')
    return run
  }
  const screens=[]
  for(let i=0;i<Number(process.env.ROTOR_TABS||6);i++)screens.push(await tab())
  async function sample(){
    let bytes=0
    for(const {call} of tabs)bytes+=(await call('Runtime.getHeapUsage')).usedSize
    lastHeap=Math.round(bytes/104858)/10
    activeSeconds+=pendingSeconds
    pendingSeconds=0
    report({tabs:tabs.length,stage:'RUNNING'})
  }
  await sample()
  for(let n=0;n<Number(process.env.ROTOR_ROUNDS||10);n++){
    await Promise.all(screens.map(run=>run("document.querySelector('.sj-sort')?.click()")))
    await sleep(500)
    for(const run of screens)if(await run("document.querySelector('th[aria-sort]')?.ariaSort")!==(n%2?'ascending':'descending'))throw Error('Sort failed')
  }
  await sample()
  if(checkRoutes){
    const run=screens[0]
    async function click(selector){
      for(let i=0;i<40;i++){
        if(await run("!!document.querySelector("+JSON.stringify(selector)+")")){
          await run("document.querySelector("+JSON.stringify(selector)+").click()")
          await sleep(200)
          return
        }
        await sleep(100)
      }
      throw Error('Missing '+selector+' '+await run('document.body.innerText.slice(-400)'))
    }
    for(const text of ['yield check','952','profile saved']){
      await click(text==='yield check'?'.mes-failures-table a':'.route-trace nav button:nth-child('+(text==='952'?2:3)+')')
      for(let i=0;i<50&&!await run('document.body.innerText.toLowerCase().includes('+JSON.stringify(text)+')');i++)await sleep(100)
      if(!await run('document.body.innerText.toLowerCase().includes('+JSON.stringify(text)+')')) throw Error(await run('document.body.innerText.slice(-400)'))
    }
    await click('.route-trace nav button:nth-child(2)')
    if(await run('window.summaryReads')!==1)throw Error('Expected cached summary')
    await click('.jobs-head-actions button:last-child')
    if(await run('window.summaryReads')!==2)throw Error('Refresh should invalidate cache')
    await click('.route-trace .rt-bar button')
    await click('.route-trace tbody button')
    await click('.jobs-page > nav button')
    await click('.sj-actions button')
    await click('.mes-failures-table a')
    await click('.rt-events details summary')
    console.log('PASS: queue, failures, route list and all trace tabs')
  }
  if(soak||smoke){
    if(restarts)report({stage:'RECONNECTED'})
    lastTick=Date.now()
    while(activeSeconds<(smoke?2:72*3600)){
      if(smoke&&!simulated){
        simulated=true
        lastTick-=3600000
        tick()
        tabs[0].ws.close()
        await sleep(200)
      }
      for(let i=0;i<(smoke?1:60);i++){
        if(existsSync(log+'.stop'))return 'STOPPED'
        await sleep(1000)
        tick()
        if(tabs.some(t=>t.ws.readyState!==1))throw Error('Socket disconnected')
      }
      const expected=[]
      for(const run of screens){
        const before=await run("document.querySelector('th[aria-sort]')?.ariaSort")
        if(!before)throw Error('Missing queue')
        expected.push(before==='ascending'?'descending':'ascending')
        await run("document.querySelector('.sj-sort').click()")
      }
      await sleep(1000)
      for(const [i,run] of screens.entries())if(await run("document.querySelector('th[aria-sort]')?.ariaSort")!==expected[i])throw Error("Sort failed")
      tick()
      await sample()
      failures=0
    }
  }
  return 'PASS'
}finally{
  if(tabs[0]?.ws.readyState===1)await tabs[0].call('Browser.close').catch(()=>{})
  for(const {ws} of tabs)ws.close()
  if(browser.exitCode===null)browser.kill()
}
}
try{
  for(;;){
    try{
      const result=await session()
      if(smoke&&(gaps!==1||restarts!==1||activeSeconds>10))throw Error('Unexpected resume accounting')
      report({result,soak})
      break
    }catch(error){
      if(!(soak||smoke)||!/socket|fetch failed|timeout|ECONN|browser debug port/i.test(String(error))||++failures>4)throw error
      pendingSeconds=0
      restarts++
      report({stage:'RECONNECTING',error:String(error)})
      await sleep(1000*failures)
    }
  }
}catch(error){
  report({result:'FAILED',error:String(error)})
  throw error
}finally{server.close()}
