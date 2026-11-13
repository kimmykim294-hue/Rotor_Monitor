/* eslint-disable react-hooks/exhaustive-deps, react-hooks/set-state-in-effect */
import { useEffect, useState } from 'react'
import { startDurationRefresh } from '../utils/durationRefresh.js'

// Shared visible-only polling lifecycle, bounded request time and cancellation.
export function useMachineDirectory(loader, dependencies) {
 const key=JSON.stringify(dependencies)
 const [state,setState]=useState({key,data:null,error:'',loading:true})
 useEffect(()=>{
  setState({key,data:null,error:'',loading:true})
  return startDurationRefresh({
   document,timers:window,
   load:signal=>loader({signal}),
   onData:data=>setState({key,data,error:'',loading:false}),
   onError:error=>setState(previous=>({key,data:previous.key===key?previous.data:null,error,loading:false}))
  })
 },[key])
 return state.key===key?state:{data:null,error:'',loading:true}
}
