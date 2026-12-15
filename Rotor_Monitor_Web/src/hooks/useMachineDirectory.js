/* eslint-disable react-hooks/set-state-in-effect */
import { useEffect, useRef, useState } from 'react'
import { startDurationRefresh } from '../utils/durationRefresh.js'

// Shared visible-only polling lifecycle, bounded request time and cancellation.
export function useMachineDirectory(loader, dependencies, refreshRevision = 0, changes, machinesOnly = false) {
 const previousChanges = useRef(changes)
 const key=JSON.stringify(dependencies)
 const [state,setState]=useState({key,data:null,error:'',loading:true})
 const loaderRef=useRef(loader)
 const refreshRef=useRef(null)
 const lastRefreshRevision=useRef(refreshRevision)
 useEffect(()=>{loaderRef.current=loader},[loader])
 useEffect(()=>{
  lastRefreshRevision.current = refreshRevision
  previousChanges.current = changes
  setState({key,data:null,error:'',loading:true})
  const lifecycle=startDurationRefresh({
   document,timers:window,
   load:signal=>loaderRef.current({signal}),
   onData:data=>setState({key,data,error:'',loading:false}),
   onError:error=>setState(previous=>({key,data:previous.key===key?previous.data:null,error,loading:false}))
  })
  refreshRef.current=lifecycle.refresh
  return ()=>{ refreshRef.current=null; lifecycle() }
 // A new query already loads the latest data.
 // eslint-disable-next-line react-hooks/exhaustive-deps
 },[key])
 useEffect(() => {
  if (previousChanges.current === changes || !changes) return
  previousChanges.current = changes
  const items = state.data?.items
  if (!machinesOnly || changes.directoryChanged || !items?.length ||
      items.some(item => changes.machines.includes(item.machineId))) {
   refreshRef.current?.()
  }
 }, [changes, machinesOnly, state.data])
 useEffect(()=>{
  if(refreshRevision===lastRefreshRevision.current)return
  lastRefreshRevision.current=refreshRevision
  refreshRef.current?.()
 },[refreshRevision])
 return state.key===key?state:{data:null,error:'',loading:true}
}
