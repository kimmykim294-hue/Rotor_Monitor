import { PageTitle } from '../components/Dashboard.jsx'
import WorkOrderRetention from '../components/WorkOrderRetention.jsx'
import { navigate } from '../useRoute.js'

export default function WorkOrderRetentionPage({ system,systemKey }) {
  return <>
    <PageTitle system={system} title="WO Retention" sub="All work orders and their current retention status" showActions={false} back={() => navigate(`/${systemKey}/query-wo`)}/>
    <WorkOrderRetention processType={system.processType} onSelect={workOrder => navigate(`/${systemKey}/query-wo?workOrder=${encodeURIComponent(workOrder)}`)}/>
  </>
}
