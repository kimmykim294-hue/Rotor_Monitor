using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Planning.Services;

public static class WorkOrderGroupQuery
{
    public static async Task<Dictionary<string, GroupTotal>> LoadAsync(RotorMonitorDbContext db,
        string[] workOrders, string processType, CancellationToken token)
    {
        // Bounded by the current page. Never scan raw production history here.
        var groups = await db.WorkOrderGroups.Include(x => x.WorkOrderRecord).AsNoTracking().Where(x => workOrders.Contains(x.WorkOrderRecord!.WorkOrderNumber) && x.ProcessType == processType)
            .OrderBy(x => x.GroupName).ToListAsync(token);
        var machines = await (from summary in db.WorkOrderGroupMachines.AsNoTracking()
            join machine in db.Machines.AsNoTracking() on summary.MachineRefId equals machine.Id into names
            from machine in names.DefaultIfEmpty()
            join state in db.MachineStates.AsNoTracking() on summary.MachineRefId equals state.MachineRefId into states
            from state in states.DefaultIfEmpty()
            where workOrders.Contains(summary.WorkOrderRecord!.WorkOrderNumber) && summary.ProcessType == processType
            select new { WorkOrder = summary.WorkOrderRecord!.WorkOrderNumber, summary.GroupName, MachineId = summary.Machine.MachineId,
                MachineName = machine == null ? summary.Machine.MachineId : machine.MachineName, summary.PassQty,
                Status = state == null ? null : state.Status,
                LastHeartbeatAt = state == null ? (DateTimeOffset?)null : state.LastHeartbeatAt,
                ProcessType = machine == null ? null : machine.ProcessType })
            .ToListAsync(token);
        // A result can reach multiple destinations. Keep labels separate from local counts.
        var processCode = ProductionProcessValueConverter.ToCode(processType);
        var sent = await db.Database.SqlQuery<SentGroup>($"""
            SELECT DISTINCT d.wo AS "WorkOrder", upper(trim(coalesce(e."GroupName", ''))) AS "LocalGroup",
                trim(route.value->>'Group') AS "Destination"
            FROM mes_delivery d
            JOIN production_result_events e ON e."Id" = d.result_id
            CROSS JOIN LATERAL jsonb_array_elements(
                CASE jsonb_typeof(d.destination)
                    WHEN 'array' THEN d.destination
                    WHEN 'object' THEN jsonb_build_array(d.destination)
                    ELSE '[]'::jsonb END) route
            WHERE d.wo = ANY({workOrders}) AND d.process = {processCode}
                AND d.state = mes_delivery_state_code('SENT')
                AND e."Disposition" = 1 AND e."ProcessType" = {processCode}
                AND nullif(trim(route.value->>'Group'), '') IS NOT NULL
            """).ToListAsync(token);
        var destinations = sent.ToLookup(x => (x.WorkOrder, x.LocalGroup), x => x.Destination);
        var machineLookup = machines.ToLookup(x => (x.WorkOrder, x.GroupName));
        var ready = await db.Database.SqlQueryRaw<bool>(
            "SELECT (\"LastId\" >= \"TargetId\") AS \"Value\" FROM work_order_group_backfill WHERE \"Id\" = 1")
            .SingleAsync(token);
        return workOrders.ToDictionary(wo => wo, wo =>
        {
            var items = groups.Where(x => x.WorkOrderRecord!.WorkOrderNumber == wo).Select(x => new GroupItem(x.GroupName,
                machineLookup[(wo, x.GroupName)].OrderBy(m => m.MachineName)
                    .Select(m => new GroupMachine(m.MachineId, m.MachineName, m.PassQty, m.Status, m.LastHeartbeatAt, m.ProcessType)).ToArray(),
                destinations[(wo, x.GroupName)].Order(StringComparer.Ordinal).ToArray())).ToArray();
            return new GroupTotal(items.Sum(x => x.Machines.Sum(m => (long)m.PassQty)), ready, items);
        });
    }

    public sealed record GroupMachine(string MachineId, string MachineName, int PassQty,
        string? Status = null, DateTimeOffset? LastHeartbeatAt = null, string? ProcessType = null);
    private sealed record SentGroup(string WorkOrder, string LocalGroup, string Destination);
    public sealed record GroupItem(string GroupName, GroupMachine[] Machines, string[] MesGroups);
    public sealed record GroupTotal(long LocalActualQty, bool HistoryReady, GroupItem[] Groups);
}
