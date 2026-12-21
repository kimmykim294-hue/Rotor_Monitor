using RotorMonitor.Api.Planning.Services;
using System.Data;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.SignalR;
using Npgsql;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Realtime;

namespace RotorMonitor.Api.Production.Services;

public sealed partial class ProductionResultService
{
    private async Task EnsureMachinePlanningFallbackAsync(WorkOrder workOrder, string? lineCode,
        DateTimeOffset receivedAt, CancellationToken token)
    {
        var line = lineCode?.Trim() ?? "";
        if (!(line.StartsWith("AMF", StringComparison.OrdinalIgnoreCase) ||
              line.StartsWith("AHF", StringComparison.OrdinalIgnoreCase) ||
              line.StartsWith("STF", StringComparison.OrdinalIgnoreCase))) return;
        // Avoid locking an already active planning row for the entire ingestion transaction.
        if (await db.PlanningSchedules.AsNoTracking().AnyAsync(p =>
            p.WorkOrderNumber == workOrder.WorkOrderNumber && p.PreparationStatus != "EXPIRED_UNUSED", token))
            return;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM planning_schedule_part_targets t USING planning_schedules p
            WHERE t.planning_schedule_id=p."Id" AND p."WorkOrderNumber"={workOrder.WorkOrderNumber}
              AND p."PreparationStatus"='EXPIRED_UNUSED'
            """, token);
        // SourceScheduleId from Planning is positive. A negative WorkOrder Id is stable,
        // unique and cannot collide with a real Planning schedule. The WO unique index is
        // the final idempotency guard when several machines report the same WO concurrently.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO planning_schedules
                ("SourceScheduleId","ScheduleNo","SourceType","WorkOrderRefId","WorkOrderNumber","Model",
                 "TargetQtySnapshot","LineCode","DpsStartDate","MesStartDate","SourceUpdatedAt","LastSyncedAt",
                 "PreparationStatus","PartTargetsReady","ModelProfileFound","ProfileRouteReady",
                 "ReadyForProduction","ReadyForMesDelivery","AttemptCount")
            VALUES ({-workOrder.Id},{"MACHINE_FALLBACK"},{"MACHINE_FALLBACK"},{workOrder.Id},
                {workOrder.WorkOrderNumber},{workOrder.Model},{workOrder.TargetQty},{line},{receivedAt},{receivedAt},
                {receivedAt},{receivedAt},{"DISCOVERED"},false,false,false,false,false,0)
            ON CONFLICT ("WorkOrderNumber") DO UPDATE SET
                "SourceScheduleId"=EXCLUDED."SourceScheduleId","ScheduleNo"=EXCLUDED."ScheduleNo",
                "SourceType"=EXCLUDED."SourceType","WorkOrderRefId"=EXCLUDED."WorkOrderRefId",
                "Model"=EXCLUDED."Model","TargetQtySnapshot"=EXCLUDED."TargetQtySnapshot",
                "LineCode"=EXCLUDED."LineCode","RouteCode"=NULL,"Flag"=NULL,
                "DpsStartDate"=EXCLUDED."DpsStartDate","MesStartDate"=EXCLUDED."MesStartDate",
                "SourceUpdatedAt"=EXCLUDED."SourceUpdatedAt","LastSyncedAt"=EXCLUDED."LastSyncedAt",
                "PreparationStatus"='DISCOVERED',"PartTargetsReady"=false,"ModelProfileFound"=false,
                "ProfileRouteReady"=false,"ReadyForProduction"=false,"ReadyForMesDelivery"=false,
                "LastError"=NULL,"PreparedAt"=NULL,"NextRetryAt"=NULL,"ExpiredAt"=NULL,"AttemptCount"=0
            WHERE planning_schedules."PreparationStatus"='EXPIRED_UNUSED'
            """, token);
    }

    private async Task ConsumePlanningScheduleAsync(WorkOrder workOrder, DateTimeOffset consumedAt,
        CancellationToken token)
    {
        var schedule = await db.PlanningSchedules.AsNoTracking().Where(x => x.WorkOrderRefId == workOrder.Id &&
                x.SourceType == "PLANNING" && x.PartTargetsReady &&
                (x.PreparationStatus == "READY" || x.PreparationStatus == "OVERDUE_WAITING"))
            .Select(x => new { x.Id, x.SourceScheduleId, x.WorkOrderNumber, x.Model, x.LineCode,
                x.RouteCode, x.DpsStartDate, x.SourceUpdatedAt })
            .SingleOrDefaultAsync(token);
        if (schedule is null) return;
        var fingerprint = PlanningRevisionFingerprint.Create(schedule.SourceScheduleId,
            schedule.DpsStartDate, schedule.RouteCode, schedule.Model, schedule.LineCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO planning_schedule_receipts
                ("SourceScheduleId","WorkOrderRefId","WorkOrderNumber","Outcome","RevisionFingerprint",
                 "SourceUpdatedAt","ClosedAt","PurgeAfter")
            VALUES ({schedule.SourceScheduleId},{workOrder.Id},{schedule.WorkOrderNumber},
                {PlanningScheduleReceiptOutcomes.Consumed},{fingerprint},{schedule.SourceUpdatedAt},
                {consumedAt},{consumedAt.AddDays(_planningReceiptDays)})
            ON CONFLICT ("SourceScheduleId") DO UPDATE SET "Outcome"={PlanningScheduleReceiptOutcomes.Consumed},
                "WorkOrderRefId"=EXCLUDED."WorkOrderRefId",
                "RevisionFingerprint"=EXCLUDED."RevisionFingerprint",
                "SourceUpdatedAt"=GREATEST(planning_schedule_receipts."SourceUpdatedAt",EXCLUDED."SourceUpdatedAt"),
                "ClosedAt"=EXCLUDED."ClosedAt","PurgeAfter"=EXCLUDED."PurgeAfter"
            """, token);
        await db.PlanningSchedules.Where(x => x.Id == schedule.Id).ExecuteDeleteAsync(token);
    }
}
