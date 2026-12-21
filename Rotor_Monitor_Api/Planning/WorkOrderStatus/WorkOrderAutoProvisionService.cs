using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Planning.Services;

public sealed class WorkOrderAutoProvisionService(
    RotorMonitorDbContext db,
    ExternalWorkOrderClient externalClient,
    TimeProvider timeProvider)
{

    public async Task EnsureExistsAsync(string workOrderNumber, CancellationToken cancellationToken)
    {
        var existingId = await db.WorkOrders.AsNoTracking().Where(x => x.WorkOrderNumber == workOrderNumber)
            .Select(x => (long?)x.Id).SingleOrDefaultAsync(cancellationToken);
        if (existingId.HasValue) { await PromotePlanningTargetsAsync(workOrderNumber, existingId.Value, cancellationToken); return; }

        var provisionLock = BoundedKeyedLock.For($"provision:{workOrderNumber}");
        await provisionLock.WaitAsync(cancellationToken);
        try
        {
            if (await db.WorkOrders.AsNoTracking().AnyAsync(
                x => x.WorkOrderNumber == workOrderNumber, cancellationToken))
                return;

            var detail = await externalClient.GetDetailAsync(workOrderNumber, cancellationToken);
            var now = timeProvider.GetUtcNow();
            var entity = new WorkOrder
            {
                WorkOrderNumber = detail.WorkOrderNumber,
                Model = detail.Model,
                TargetQty = detail.TargetQty,
                Status = "ACTIVE",
                CreatedAt = now,
                UpdatedAt = now
            };
            db.WorkOrders.Add(entity);

            try
            {
                await db.SaveChangesAsync(cancellationToken);
                await PromotePlanningTargetsAsync(workOrderNumber, entity.Id, cancellationToken);
            }
            catch (DbUpdateException exception)
                when (exception.InnerException is PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                db.Entry(entity).State = EntityState.Detached;
                var racedId = await db.WorkOrders.AsNoTracking().Where(x => x.WorkOrderNumber == workOrderNumber)
                    .Select(x => (long?)x.Id).SingleOrDefaultAsync(cancellationToken);
                if (!racedId.HasValue) throw;
                await PromotePlanningTargetsAsync(workOrderNumber, racedId.Value, cancellationToken);
            }
        }
        finally
        {
            provisionLock.Release();
        }
    }

    private async Task PromotePlanningTargetsAsync(string workOrder, long workOrderId, CancellationToken token)
    {
        var now = timeProvider.GetUtcNow();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO work_order_part_targets(work_order_id,part_no,plan_qty,first_result_at,resolved_at,lookup_status)
            SELECT {workOrderId},t.part_no,t.plan_qty,{now},{now},{(short)PartTargetLookupStatus.Ready}
            FROM planning_schedule_part_targets t JOIN planning_schedules p ON p."Id"=t.planning_schedule_id
            WHERE p."WorkOrderNumber"={workOrder} AND p."PreparationStatus"<>'EXPIRED_UNUSED'
            ON CONFLICT(work_order_id,part_no) DO UPDATE SET plan_qty=EXCLUDED.plan_qty,
                resolved_at=EXCLUDED.resolved_at,lookup_status=EXCLUDED.lookup_status,
                last_lookup_error=NULL,next_retry_at=NULL
            """, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO work_order_part_catalogs(work_order_id,loaded_at,part_count)
            SELECT {workOrderId},{now},count(*)::integer FROM planning_schedule_part_targets t
            JOIN planning_schedules p ON p."Id"=t.planning_schedule_id
            WHERE p."WorkOrderNumber"={workOrder} AND p."PreparationStatus"<>'EXPIRED_UNUSED'
            HAVING count(*)>0 ON CONFLICT(work_order_id) DO UPDATE SET
                loaded_at=EXCLUDED.loaded_at,part_count=EXCLUDED.part_count
            """, token);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE planning_schedules SET "WorkOrderRefId"={workOrderId},"PreparationStatus"='DISCOVERED',
                "LastError"=NULL,"LastSyncedAt"={now} WHERE "WorkOrderNumber"={workOrder}
                AND "WorkOrderRefId" IS NULL AND "PreparationStatus"<>'EXPIRED_UNUSED'
            """, token);
    }
}
