// One request at a time; schedule the next round only after completion.
export function startDurationRefresh({load, onData, onError, document, timers = globalThis,
 interval = 30000, timeout = 15000}) {
 let stopped = false, controller = null, round = 0, nextTimer = null, timeoutTimer = null, refreshPending = false
 const clear = () => { timers.clearTimeout(nextTimer); timers.clearTimeout(timeoutTimer) }
 const run = async () => {
  if (stopped || document.visibilityState !== 'visible') return
  if (controller) { refreshPending = true; return }
  refreshPending = false
  timers.clearTimeout(nextTimer)
  const id = ++round
  const request = new AbortController()
  controller = request
  timeoutTimer = timers.setTimeout(() => request.abort(), timeout)
  try {
   const data = await load(request.signal)
   if (!data) throw new Error('Machine durations are unavailable.')
   if (!stopped && id === round && !request.signal.aborted) onData(data)
  } catch (error) {
   if (!stopped && id === round)
    onError(request.signal.aborted ? 'Request timed out. Retrying automatically.' : error.message)
  } finally {
   if (id === round) {
    timers.clearTimeout(timeoutTimer)
    controller = null
    if (!stopped && document.visibilityState === 'visible')
     nextTimer = timers.setTimeout(run, refreshPending ? 0 : interval)
   }
  }
 }
 const visibility = () => {
  if (document.visibilityState === 'visible' && controller) return
  clear()
  if (document.visibilityState !== 'visible') { ++round; controller?.abort(); controller = null }
  else run()
 }
 document.addEventListener('visibilitychange', visibility)
 run()
 const stop = () => { stopped = true; ++round; clear(); controller?.abort(); document.removeEventListener('visibilitychange', visibility) }
 // Signal-driven refreshes share the same single-flight lifecycle as polling.
 // Bursts collapse into at most one follow-up request while a request is active.
 stop.refresh = run
 return stop
}
