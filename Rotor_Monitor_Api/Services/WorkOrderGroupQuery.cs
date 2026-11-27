using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;

namespace RotorMonitor.Api.Services;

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
        var machineLookup = machines.ToLookup(x => (x.WorkOrder, x.GroupName));
        var ready = await db.Database.SqlQueryRaw<bool>(
            "SELECT (\"LastId\" >= \"TargetId\") AS \"Value\" FROM work_order_group_backfill WHERE \"Id\" = 1")
            .SingleAsync(token);
        return workOrders.ToDictionary(wo => wo, wo =>
        {
            var items = groups.Where(x => x.WorkOrderRecord!.WorkOrderNumber == wo).Select(x => new GroupItem(x.GroupName,
                x.MesPassQty, x.MesSyncedAt, x.MesSyncError,
                machineLookup[(wo, x.GroupName)].OrderBy(m => m.MachineName)
                    .Select(m => new GroupMachine(m.MachineId, m.MachineName, m.PassQty, m.Status, m.LastHeartbeatAt, m.ProcessType)).ToArray())).ToArray();
            var complete = ready && items.Length > 0 && items.All(x => x.GroupName.Length > 0 && x.MesPassQty != null);
            return new GroupTotal(complete ? items.Sum(x => (long)x.MesPassQty!.Value) : null,
                items.Sum(x => (long)(x.MesPassQty ?? 0)), items.Sum(x => x.Machines.Sum(m => (long)m.PassQty)),
                ready, items);
        });
    }

    public sealed record GroupMachine(string MachineId, string MachineName, int PassQty,
        string? Status = null, DateTimeOffset? LastHeartbeatAt = null, string? ProcessType = null);
    public sealed record GroupItem(string GroupName, int? MesPassQty, DateTimeOffset? MesSyncedAt,
        string? MesSyncError, GroupMachine[] Machines);
    public sealed record GroupTotal(long? ActualQty, long KnownMesQty, long LocalActualQty, bool HistoryReady, GroupItem[] Groups);
}
