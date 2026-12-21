import { navigate } from '../useRoute.js'
import './WorkOrderLink.css'

export default function WorkOrderLink({ value, className = '' }) {
  const number = String(value ?? '').trim()
  if (!number || number === '—' || number === '-') return value || '—'
  function open(event) {
    event.preventDefault()
    event.stopPropagation()
    navigate('/wo-yield?workOrder=' + encodeURIComponent(number))
  }
  return <span role="link" tabIndex={0} className={('wo-yield-link ' + className).trim()}
    aria-label={'ดูรายละเอียด WO ' + number + ' ใน WO Yield'}
    title="ดับเบิลคลิกเพื่อดูรายละเอียด WO"
    onClick={event => {
      event.preventDefault()
      event.stopPropagation()
      if (event.detail === 0) open(event)
    }}
    onDoubleClick={open}
    onKeyDown={event => {
      if (event.key === 'Enter' || event.key === ' ') open(event)
    }}>{number}</span>
}
