import { effectiveMachineStatus } from '../utils/machineStatus.js'
import { toUiStatus } from '../api/rotorApi.js'
import './WorkOrderGroups.css'

export function WorkOrderGroups({ workOrder, machineStates, statusNow, openMachine,processType }) {
  const groups = Array.isArray(workOrder?.groups) ? workOrder.groups.filter(Boolean) : []
  return <div className="wo-production-groups">
    {!workOrder?.historyReady && <p className="wo-group-note" role="status">Preparing historical group totals… Quantities may be incomplete.</p>}
    {groups.map((group, groupIndex) => {
      const machines = Array.isArray(group.machines) ? group.machines.filter(Boolean) : []
      const destinations = group.mesGroups?.join(' / ')
      return <details className="wo-production-group" key={`${group.groupName || 'unknown'}-${groupIndex}`}>
      <summary>
        <span className="wo-group-name">{destinations || group.groupName || 'No confirmed MES group'}
          <small>
            {destinations && <span className="wo-sent">MES sent</span>}
            {machines.length} {machines.length === 1 ? 'machine' : 'machines'}
          </small>
        </span>
        <span className="wo-group-quantity">{machines.reduce((sum,machine)=>sum+Number(machine.passQty || 0),0).toLocaleString()}<small>Local PASS · pcs</small></span>
      </summary>
      <div className="wo-group-machines">{machines.map(machine => {
        const event = machineStates?.[machine.machineId]
        const state = event && Number.isFinite(Date.parse(event.lastHeartbeatAt)) &&
          (!machine.lastHeartbeatAt || Date.parse(event.lastHeartbeatAt) >= Date.parse(machine.lastHeartbeatAt)) ? event : machine
        const status = processType && state.processType && state.processType !== processType
          ? 'Moved' : toUiStatus(effectiveMachineStatus(state.status, state.lastHeartbeatAt, statusNow))
        return <button type="button" key={machine.machineId} onClick={() => openMachine(machine.machineId)}>
          <span><b>{machine.machineName || machine.machineId}</b><small>{machine.machineId}</small><small className={`wo-machine-status status-${status.toLowerCase()}`}>{status}</small></span>
          <span className="wo-group-quantity"><b>{Number(machine.passQty).toLocaleString()}</b><small>Local PASS · pcs</small></span>
        </button>
      })}</div>
    </details>})}
    {workOrder?.historyReady && groups.length === 0 && <p className="wo-group-note">No production results with group details available.</p>}
  </div>
}
