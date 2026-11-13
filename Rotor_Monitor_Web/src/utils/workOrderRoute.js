const validProcesses=new Set(['balance','magnet'])

export function readWorkOrderRoute(search) {
 const params=new URLSearchParams(search)
 const workOrder=(params.get('workOrder')||'').trim()
 const selected=params.get('process')
 return {workOrder,process:workOrder&&validProcesses.has(selected)?selected:null}
}

export function workOrderRoute(systemKey,workOrder,process=null) {
 const system=validProcesses.has(systemKey)?systemKey:'balance'
 const params=new URLSearchParams()
 const number=workOrder.trim()
 if(number)params.set('workOrder',number)
 if(number&&validProcesses.has(process))params.set('process',process)
 return `/${system}/query-wo${params.size?`?${params}`:''}`
}
