using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed partial class DashboardQueryService
{
    private sealed record OpenPage(int Total, int Running, int Idle, int Offline, int Page,
        int Pages, DateTimeOffset AsOf, object[] Items);

    public async Task<object> GetOpenOrdersAsync(string processType, string status, string? search,
        int page, string? workOrder, CancellationToken token)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(
            System.Data.IsolationLevel.RepeatableRead, token);
        var now = timeProvider.GetUtcNow();
        object result = workOrder == null
            ? await ReadOpenOrdersAsync(processType, now, status, search, page, false, token)
            : await ReadOrderMachinesAsync(processType, workOrder, now, token);
        await snapshot.CommitAsync(token);
        return result;
    }

    private IQueryable<MachineState> OnlineAssignments(string processType, DateTimeOffset now)
    {
        var cutoff = now - MachineStatus.HeartbeatTimeout;
        // A machine can still report production while its master record is inactive.
        return db.MachineStates.AsNoTracking().Where(m => m.Machine.ProcessType == processType &&
            m.CurrentWorkOrderRefId != null &&
            m.LastHeartbeatAt >= cutoff && m.Status != MachineStatus.Offline);
    }

    private async Task<OpenPage> ReadOpenOrdersAsync(string processType, DateTimeOffset now, string status,
        string? search, int page, bool preview, CancellationToken cancellationToken)
    {
        var cutoff = now.AddMinutes(-Math.Max(1, timeOptions.Value.RunningWorkOrderInactivityMinutes));
        var open = db.WorkOrderProcessSummaries.AsNoTracking()
            .Where(s => s.ProcessType == processType && s.Status == "ACTIVE");
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            var matches = db.Database.SqlQuery<long>($"""
                SELECT DISTINCT work_order_id AS "Value" FROM work_order_part_targets
                WHERE strpos(lower(part_no),lower({term})) > 0
                """);
            var machines = db.MachineStates.Where(m => m.Machine.ProcessType == processType &&
                (m.Machine.MachineId.ToLower().Contains(term.ToLower()) ||
                 m.Machine.MachineName.ToLower().Contains(term.ToLower()))).Select(m => m.CurrentWorkOrderRefId);
            open = open.Where(s => s.WorkOrderRecord!.WorkOrderNumber.ToLower().Contains(term.ToLower()) ||
                s.WorkOrderRecord.Model.ToLower().Contains(term.ToLower()) ||
                matches.Contains(s.WorkOrderRefId) || machines.Contains(s.WorkOrderRefId));
        }

        // The overview already owns a repeatable-read snapshot. Only materialize live
        // assignments and the requested page, never the full history or event stream.
        var connected = OnlineAssignments(processType, now)
            .Where(m => open.Select(s => s.WorkOrderRefId).Contains(m.CurrentWorkOrderRefId!.Value));
        // WO activity follows recent server receipts even between machine cycles.
        var assignments = connected.Select(m => new {
            Id = m.CurrentWorkOrderRefId!.Value, m.Machine.MachineId,
            Active = m.LastProductionSentAt >= cutoff && m.LastProductionSentAt <= now
        });
        if (preview) assignments = assignments.Where(m => m.Active);
        var machinesByOrder = (await assignments.OrderBy(m => m.MachineId)
            .ToArrayAsync(cancellationToken)).ToLookup(m => m.Id);
        var onlineIds = machinesByOrder.Select(g => g.Key).ToArray();
        var running = machinesByOrder.Select(g => new {
            Id = g.Key, Active = g.Where(m => m.Active).ToArray()
        }).Where(g => g.Active.Length > 0)
            .ToDictionary(g => g.Id, g => g.Active);
        var selected = running.Keys.ToArray();
        var total = await open.CountAsync(cancellationToken);
        var idle = onlineIds.Length - running.Count;
        var offline = total - onlineIds.Length;
        var count = status switch { "running" => running.Count, "idle" => idle, "offline" => offline, _ => total };
        var size = preview ? 5 : 20;
        var pages = Math.Max(1, (count + size - 1) / size);
        page = Math.Min(page, pages);

        open = status switch {
            "running" => open.Where(s => selected.Contains(s.WorkOrderRefId)),
            "idle" => open.Where(s => onlineIds.Contains(s.WorkOrderRefId) && !selected.Contains(s.WorkOrderRefId)),
            "offline" => open.Where(s => !onlineIds.Contains(s.WorkOrderRefId)),
            _ => open
        };
        if (count == 0) return new(total, running.Count, idle, offline, page, pages, now, []);
        // ResultAt comes from the machine and may be delayed or use a different calendar.
        // Use the latest server receipt for this WO/process, including disconnected machines.
        var receipts = db.ProductionResultEvents.AsNoTracking().Where(e =>
            e.ProcessType == processType && e.Disposition == "PRODUCTION" && e.ReceivedAt <= now);
        var rows = await open.Select(s => new {
                Id=s.WorkOrderRefId, s.UpdatedAt, WorkOrder=s.WorkOrderRecord!.WorkOrderNumber,
                s.WorkOrderRecord.Model, s.WorkOrderRecord.TargetQty, ActualQty=s.CurrentPassQty,
                LastReceivedAt=receipts.Where(e => e.WorkOrderRefId == s.WorkOrderRefId)
                    .OrderByDescending(e => e.ReceivedAt).Select(e => (DateTimeOffset?)e.ReceivedAt).FirstOrDefault()
            })
            .OrderByDescending(s => s.LastReceivedAt ?? DateTimeOffset.MinValue)
            .ThenBy(s => s.Id).Skip((page-1)*size).Take(size)
            .ToArrayAsync(cancellationToken);
        var runningIds = rows.Select(r => r.Id).ToArray();
        RunningPart[] runningParts = runningIds.Length == 0 ? [] :
            await db.Database.SqlQuery<RunningPart>($"""
                SELECT t.work_order_id AS "OrderId", t.part_no AS "PartNo",
                       t.plan_qty AS "PlanQty", t.lookup_status AS "LookupStatus",
                       COALESCE(p.current_pass_qty,0) AS "PassQty",
                       COALESCE(p.additional_qty,0) AS "AdditionalQty"
                FROM work_order_part_targets t
                LEFT JOIN work_order_part_progress p ON p.work_order_id=t.work_order_id
                    AND p.part_no=t.part_no AND p.process={ProductionProcessValueConverter.ToCode(processType)}
                WHERE t.work_order_id=ANY({runningIds})
                ORDER BY t.part_no
                """).ToArrayAsync(cancellationToken);
        var parts = runningParts.ToLookup(p => p.OrderId);

        var items = rows.Select(r => {
            var online = machinesByOrder[r.Id];
            var active = running.GetValueOrDefault(r.Id) ?? [];
            return (object)new {
                r.WorkOrder, r.Model, r.TargetQty, r.ActualQty, r.UpdatedAt, localActualQty=r.ActualQty,
                progressPercent = r.TargetQty <= 0 ? 0 : Math.Min(100m,r.ActualQty*100m/r.TargetQty),
                status="ACTIVE", activity=active.Length > 0 ? "running" : online.Any() ? "idle" : "offline",
                machineCount=active.Length, onlineCount=online.Count(),
                machineIds=(preview ? active.AsEnumerable() : online).Select(x => x.MachineId).ToArray(),
                lastResultAt=r.LastReceivedAt,
                parts=parts[r.Id].Select(p => new { p.PartNo, p.PassQty, p.AdditionalQty,
                    targetQty=p.PlanQty+p.AdditionalQty, needsReview=p.LookupStatus==(short)PartTargetLookupStatus.NeedsReview })
            };
        }).ToArray();
        return new(total, running.Count, idle, offline, page, pages, now, items);
    }

    private async Task<object> ReadOrderMachinesAsync(string processType, string workOrder, DateTimeOffset now, CancellationToken token)
    {
        var id = await db.WorkOrderProcessSummaries.AsNoTracking().Where(s => s.ProcessType == processType &&
            s.Status == "ACTIVE" && s.WorkOrderRecord!.WorkOrderNumber == workOrder)
            .Select(s => (long?)s.WorkOrderRefId).SingleOrDefaultAsync(token);
        if (id == null) return new { closed=true };
        var machines = await OnlineAssignments(processType, now).Where(m => m.CurrentWorkOrderRefId == id)
            .OrderBy(m => m.Machine.MachineId).Select(m => new { m.MachineRefId, m.Machine.MachineId,
                m.Machine.MachineName, m.Status, m.LastProductionSentAt }).ToListAsync(token);
        var pass = machines.Count == 0 ? new Dictionary<long,int>() :
            await db.SerialLatestResults.AsNoTracking().Where(s => s.WorkOrderRefId == id &&
                s.ProcessType == processType && s.ProductionResultEvent.Result == "PASS" &&
                s.ProductionResultEvent.Disposition == "PRODUCTION")
                .GroupBy(s => s.ProductionResultEvent.MachineRefId)
                .Select(g => new { Id=g.Key, Qty=g.Count() }).ToDictionaryAsync(x => x.Id,x => x.Qty,token);
        return new { asOf=now, machines=machines.Select(m => new { m.MachineId, m.MachineName, m.Status,
            passQty=pass.GetValueOrDefault(m.MachineRefId), lastResultAt=m.LastProductionSentAt }) };
    }
}
