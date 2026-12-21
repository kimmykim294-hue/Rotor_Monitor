import { navigate } from '../useRoute.js'

export default function TraceLink({ wo, part, process }) {
  if (!wo) return null
  const params = new URLSearchParams({ trace: wo })
  if (part) params.set('part', part)
  if (process) params.set('process', process)
  const href = '/system-jobs?' + params
  return <a href={href} style={{display:'inline-block',color:'#08795c',fontWeight:600,fontSize:13}}
    onClick={e => {
      e.stopPropagation()
      if (!e.ctrlKey && !e.metaKey && !e.shiftKey && !e.altKey) {
        e.preventDefault()
        navigate(href)
      }
    }}>View Trace</a>
}
