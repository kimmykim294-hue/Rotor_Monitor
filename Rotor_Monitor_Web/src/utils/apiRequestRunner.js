// Coalesce refreshes into one trailing request, with no concurrent request per resource.
export function createApiRequestRunner({load,onData,onError,timers=globalThis,timeout=15000}) {
 let disposed=false,running=null,controller=null,queued=false,currentTimer=null
 const reload=()=>{
  if(disposed)return Promise.resolve()
  if(running){queued=true;return running}
  running=(async()=>{
   do {
    queued=false
    controller=new AbortController()
    const request=controller
    const timer=timers.setTimeout(()=>request.abort(),timeout)
    currentTimer=timer
    try {
     const data=await load({signal:request.signal})
     if(!disposed&&!request.signal.aborted)onData(data)
    } catch(error) {
     if(!disposed)onError(request.signal.aborted?'Request timed out. Please retry.':error.message||'Unable to load data')
    } finally {timers.clearTimeout(timer);currentTimer=null;controller=null}
   }while(queued&&!disposed)
  })().finally(()=>{running=null})
  return running
 }
 return {reload,dispose(){disposed=true;queued=false;timers.clearTimeout(currentTimer);controller?.abort()}}
}
