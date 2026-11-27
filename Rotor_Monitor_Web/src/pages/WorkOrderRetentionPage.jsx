import { PageTitle } from '../components/Dashboard.jsx'
import WorkOrderRetention from '../components/WorkOrderRetention.jsx'
import { navigate } from '../useRoute.js'

export default function WorkOrderRetentionPage({ system,systemKey }) {
  return <>
    <PageTitle system={system} title="WO Retention" sub="All work orders and their current retention status" showActions={false} back={() => navigate(`/${systemKey}/wo-yield`)}/>
    <WorkOrderRetention processType={system.processType} onSelect={workOrder => navigate(`/${systemKey}/wo-yield?workOrder=${encodeURIComponent(workOrder)}`)}/>
  </>
}
