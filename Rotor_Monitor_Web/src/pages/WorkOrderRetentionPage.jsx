import { PageTitle } from '../components/Dashboard.jsx'
import WorkOrderRetention from '../components/WorkOrderRetention.jsx'
import { navigate } from '../useRoute.js'

export default function WorkOrderRetentionPage({ system }) {
  return <>
    <PageTitle system={system} title="WO Retention" sub="All work orders and their current retention status" showActions={false} back={() => navigate('/balance/query-wo')}/>
    <WorkOrderRetention onSelect={workOrder => navigate(`/balance/query-wo?workOrder=${encodeURIComponent(workOrder)}`)}/>
  </>
}
