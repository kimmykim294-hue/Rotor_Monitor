/* eslint-disable react-hooks/exhaustive-deps, react-hooks/set-state-in-effect */
import { useCallback, useEffect, useRef, useState } from 'react'
import { createApiRequestRunner } from '../utils/apiRequestRunner.js'

export function useApiResource(loader, dependencies = [], refreshKey = 0, timeout = 15000) {
 const key=JSON.stringify(dependencies)
 const [state,setState]=useState({key,data:null,loading:true,error:''})
 const loaderRef=useRef(loader)
 const runnerRef=useRef(null)
 const previousRefresh=useRef(refreshKey)
 useEffect(()=>{loaderRef.current=loader})
 useEffect(()=>{
  previousRefresh.current=refreshKey
  setState(previous=>({key,data:previous.key===key?previous.data:null,loading:true,error:''}))
  const runner=createApiRequestRunner({
   timeout,
   load:options=>loaderRef.current(options),
   onData:data=>setState({key,data,loading:false,error:''}),
   onError:error=>setState(previous=>({key,data:previous.key===key?previous.data:null,loading:false,error}))
  })
  runnerRef.current=runner
  runner.reload()
  return ()=>{runner.dispose();if(runnerRef.current===runner)runnerRef.current=null}
 },[key,timeout])
 useEffect(()=>{
  if(previousRefresh.current!==refreshKey){previousRefresh.current=refreshKey;runnerRef.current?.reload()}
 },[refreshKey])
 const reload=useCallback(()=>runnerRef.current?.reload()??Promise.resolve(),[])
 const updateData=useCallback(value=>setState(previous=>({...previous,data:typeof value==='function'?value(previous.data):value})),[])
 const current=state.key===key?state:{data:null,loading:true,error:''}
 return {...current,reload,updateData}
}
