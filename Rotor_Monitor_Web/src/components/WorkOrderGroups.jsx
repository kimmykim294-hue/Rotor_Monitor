import { effectiveMachineStatus } from '../utils/machineStatus.js'
import { toUiStatus } from '../api/rotorApi.js'
import './WorkOrderGroups.css'

const mesErrorMessage = error => error?.includes('MES has no unambiguous quantity for this WO and group')
  ? 'Group may be incorrect — no matching Group found in MES.' : error

export function WorkOrderGroups({ workOrder, machineStates, statusNow, openMachine,processType }) {
  const groups = Array.isArray(workOrder?.groups) ? workOrder.groups.filter(Boolean) : []
  return <div className="wo-production-groups">
    {!workOrder?.historyReady && <p className="wo-group-note" role="status">Preparing historical group totals… Quantities may be incomplete.</p>}
    {groups.map((group, groupIndex) => {
      const machines = Array.isArray(group.machines) ? group.machines.filter(Boolean) : []
      return <details className="wo-production-group" key={`${group.groupName || 'unknown'}-${groupIndex}`}>
      <summary><span>{group.groupName || 'Group not provided'}<small>{machines.length} machines</small></span>
        <span className="wo-group-quantity">{group.mesPassQty == null ? 'Pending' : Number(group.mesPassQty).toLocaleString()}<small>MES · pcs</small></span>
      </summary>
      <div className="wo-group-note">
        {group.mesSyncedAt ? `Last synced ${new Date(group.mesSyncedAt).toLocaleString()}` : 'No MES quantity available yet'}
        {group.mesSyncError && <span className="wo-group-sync-error" role="status"> · {mesErrorMessage(group.mesSyncError)}</span>}
      </div>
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
