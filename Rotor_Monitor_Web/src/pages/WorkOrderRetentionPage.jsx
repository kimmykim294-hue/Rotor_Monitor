import { PageTitle } from '../components/Dashboard.jsx'
import WorkOrderRetention from '../components/WorkOrderRetention.jsx'
import { navigate } from '../useRoute.js'

export default function WorkOrderRetentionPage({ system }) {
  return <>
    <PageTitle system={system} title="WO Retention" sub="Balance and Insert work orders with their current retention status" showActions={false} back={() => navigate('/wo-yield')}/>
    <WorkOrderRetention onSelect={workOrder => navigate(`/wo-yield?workOrder=${encodeURIComponent(workOrder)}`)}/>
  </>
}
