import WorkOrderLink from '../components/WorkOrderLink.jsx'
import { usePageState } from '../hooks/usePageState.js'
import { PageTitle } from '../components/Dashboard.jsx'
import { rotorApi } from '../api/rotorApi.js'
import { useApiResource } from '../hooks/useApiResource.js'

const eventText = {
  WORK_ORDER_STARTED: {
    title: 'Work order started',
    label: 'WO',
    detail: item => ({ from: null, to: item.workOrder }),
  },
  WORK_ORDER_CHANGED: {
    title: 'Work order changed',
    label: 'WO',
    detail: item => ({ from: item.previousWorkOrder, to: item.workOrder }),
  },
  OPERATOR_STARTED: {
    title: 'Operator started',
    label: 'OP',
    detail: item => ({ from: null, to: item.operatorId }),
  },
  OPERATOR_CHANGED: {
    title: 'Operator changed',
    label: 'OP',
    detail: item => ({ from: item.previousOperatorId, to: item.operatorId }),
  },
}

function formatTimelineDate(value) {
  return new Intl.DateTimeFormat('en-GB', { dateStyle: 'medium', timeZone: 'Asia/Bangkok' }).format(new Date(value))
}

function formatTimelineTime(value) {
  return new Intl.DateTimeFormat('en-GB', { timeStyle: 'medium', timeZone: 'Asia/Bangkok' }).format(new Date(value))
}

export default function MachineProductionHistory({ machineId, system, goBack }) {
  const [page, setPage] = usePageState('pages/MachineProductionHistory.jsx:page', 1)
  const timeline = useApiResource(
    options => rotorApi.machineActivityTimeline(machineId, { page, pageSize: 15, processType: system.processType }, options),
    [machineId, page, system.processType],
  )
  const items = timeline.data?.items || []

  return <>
    <PageTitle system={system} title="Work Order & Operator History" sub={`${machineId} · Activity derived automatically from production results`} back={goBack}/>
    <section className="panel machine-timeline-panel">
      <div className="timeline-page-head"><div><h2>Activity Timeline</h2><p>Work order and operator changes from production results</p></div><span className="timeline-count">{Number(timeline.data?.total || 0).toLocaleString()} events</span></div>
      {timeline.error && <div className="api-inline-error">{timeline.error}</div>}
      {!items.length && timeline.loading && <div className="api-loading">Loading machine activity...</div>}
      {!items.length && !timeline.loading && !timeline.error && <div className="api-loading">No work order or operator changes found</div>}
      {!!items.length && <div className="machine-timeline">{items.map(item => {
        const text = eventText[item.eventType] || { title: item.eventType, detail: () => item.workOrder || '' }
        const detail = text.detail(item)
        const showValue = value => text.label === 'WO' ? <WorkOrderLink value={value}/> : value
        const operatorEvent = item.eventType.startsWith('OPERATOR')
        return <article className={'timeline-event ' + (operatorEvent ? 'operator-event' : 'work-order-event')} key={item.id}>
          <div className="timeline-when"><strong>{formatTimelineTime(item.occurredAt)}</strong><span>{formatTimelineDate(item.occurredAt)}</span></div>
          <span className="timeline-marker"/>
          <div className="timeline-event-body"><strong>{text.title}</strong><p>{detail.from ? <>{showValue(detail.from)} <b>→</b> {showValue(detail.to)}</> : showValue(detail.to)}</p><small>WO <WorkOrderLink value={item.workOrder}/>{item.operatorId ? ` · Operator ${item.operatorId}` : ''}</small></div>
        </article>
      })}</div>}
      {(timeline.data?.totalPages || 0) > 1 && <div className="timeline-pagination"><button disabled={timeline.loading || page <= 1} onClick={() => setPage(value => value - 1)}>Previous</button><span>Page <b>{page}</b> of <b>{timeline.data.totalPages}</b></span><button disabled={timeline.loading || page >= timeline.data.totalPages} onClick={() => setPage(value => value + 1)}>Next</button></div>}
    </section>
  </>
}
