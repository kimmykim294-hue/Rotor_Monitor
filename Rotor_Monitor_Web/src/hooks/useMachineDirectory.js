/* eslint-disable react-hooks/set-state-in-effect */
import { useEffect, useRef, useState } from 'react'
import { startDurationRefresh } from '../utils/durationRefresh.js'

// Shared visible-only polling lifecycle, bounded request time and cancellation.
export function useMachineDirectory(loader, dependencies, refreshRevision = 0) {
 const key=JSON.stringify(dependencies)
 const [state,setState]=useState({key,data:null,error:'',loading:true})
 const loaderRef=useRef(loader)
 const refreshRef=useRef(null)
 const lastRefreshRevision=useRef(refreshRevision)
 useEffect(()=>{loaderRef.current=loader},[loader])
 useEffect(()=>{
  setState({key,data:null,error:'',loading:true})
  const lifecycle=startDurationRefresh({
   document,timers:window,
   load:signal=>loaderRef.current({signal}),
   onData:data=>setState({key,data,error:'',loading:false}),
   onError:error=>setState(previous=>({key,data:previous.key===key?previous.data:null,error,loading:false}))
  })
  refreshRef.current=lifecycle.refresh
  return ()=>{ refreshRef.current=null; lifecycle() }
 },[key])
 useEffect(()=>{
  if(refreshRevision===lastRefreshRevision.current)return
  lastRefreshRevision.current=refreshRevision
  refreshRef.current?.()
 },[refreshRevision])
 return state.key===key?state:{data:null,error:'',loading:true}
}
