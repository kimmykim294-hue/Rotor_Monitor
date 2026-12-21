using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;

namespace RotorMonitor.Api.Production.Services;

internal enum PartTargetLookupStatus : short
{
    Pending = 1,
    Ready = 2,
    NeedsReview = 3
}

public sealed class PartTargetFullException(string workOrder, string partNo, int passQty, int targetQty)
    : Exception("This work order and part have reached their target. Check the part or change the work order before sending another result.")
{
    public string WorkOrder { get; } = workOrder;
    public string PartNo { get; } = partNo;
    public int PassQty { get; } = passQty;
    public int TargetQty { get; } = targetQty;
}

public sealed class WorkOrderProcessFullException(string workOrder, string processType)
    : Exception("This work order and process have reached all Part No targets. Change the work order before sending another result.")
{
    public string WorkOrder { get; } = workOrder;
    public string ProcessType { get; } = processType;
}

internal static class PartTargetProgress
{
    internal static string Normalize(string partNo) => partNo.Trim().ToUpperInvariant();

    internal static Task<int> CountPassAsync(RotorMonitorDbContext db, long wo, string process, string part, CancellationToken token) =>
        db.Database.SqlQuery<int>($"""
            SELECT current_pass_qty AS "Value" FROM work_order_part_progress
            WHERE work_order_id={wo} AND process={ProductionProcessValueConverter.ToCode(process)} AND part_no={part}
            UNION ALL SELECT 0 WHERE NOT EXISTS (
                SELECT 1 FROM work_order_part_progress
                WHERE work_order_id={wo} AND process={ProductionProcessValueConverter.ToCode(process)} AND part_no={part})
            LIMIT 1
            """).SingleAsync(token);

    internal static async Task<int> ApplyLatestPassDeltaAsync(RotorMonitorDbContext db, long wo, string process,
        string? oldPart, bool oldPass, string? newPart, bool newPass, DateTimeOffset updatedAt, CancellationToken token)
    {
        oldPart = string.IsNullOrWhiteSpace(oldPart) ? null : Normalize(oldPart);
        newPart = string.IsNullOrWhiteSpace(newPart) ? null : Normalize(newPart);
        var processCode = ProductionProcessValueConverter.ToCode(process);
        if (oldPass && oldPart != null && (!newPass || oldPart != newPart))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO work_order_part_progress(work_order_id,process,part_no,current_pass_qty,updated_at)
                VALUES ({wo},{processCode},{oldPart},0,{updatedAt})
                ON CONFLICT(work_order_id,process,part_no) DO UPDATE SET
                    current_pass_qty=GREATEST(0,work_order_part_progress.current_pass_qty-1),updated_at=EXCLUDED.updated_at
                """, token);
        if (newPass && newPart != null && (!oldPass || oldPart != newPart))
        {
            var updated = await db.Database.SqlQuery<int>($"""
                INSERT INTO work_order_part_progress(work_order_id,process,part_no,current_pass_qty,updated_at)
                VALUES ({wo},{processCode},{newPart},1,{updatedAt})
                ON CONFLICT(work_order_id,process,part_no) DO UPDATE SET
                    current_pass_qty=work_order_part_progress.current_pass_qty+1,updated_at=EXCLUDED.updated_at
                RETURNING current_pass_qty AS "Value"
                """).ToListAsync(token);
            return updated.Single();
        }
        return newPart == null ? 0 : await CountPassAsync(db, wo, process, newPart, token);
    }

    internal static async Task<bool> CompleteProcessWhenCatalogReachedAsync(
        RotorMonitorDbContext db, long wo, string process, DateTimeOffset completedAt,
        int retentionDays, CancellationToken token)
    {
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE work_order_process_summaries s
            SET "Status"={WorkOrderStatusValueConverter.ToCode("COMPLETED")},"CompletedAt"={completedAt},
                mes_retention_delay={TimeSpan.FromDays(retentionDays)},
                "PurgeAfter"=mes_retention_start(s."WorkOrderRefId",s."ProcessType",{completedAt})+{TimeSpan.FromDays(retentionDays)},
                "CompletionSource"={CompletionSourceValueConverter.ToCode("LOCAL_PART_TARGETS_REACHED")},
                "UpdatedAt"=GREATEST(s."UpdatedAt",{completedAt})
            WHERE s."WorkOrderRefId"={wo} AND s."ProcessType"={ProductionProcessValueConverter.ToCode(process)}
              AND s."Status"={WorkOrderStatusValueConverter.ToCode("ACTIVE")}
              AND EXISTS (SELECT 1 FROM work_order_part_catalogs c
                          WHERE c.work_order_id={wo} AND c.loaded_at IS NOT NULL AND c.part_count > 0)
              AND NOT EXISTS (
                  SELECT 1 FROM work_order_part_targets t
                  LEFT JOIN work_order_part_progress p ON p.work_order_id=t.work_order_id
                    AND p.process={ProductionProcessValueConverter.ToCode(process)} AND p.part_no=t.part_no
                  WHERE t.work_order_id={wo}
                    AND (t.lookup_status <> {(short)PartTargetLookupStatus.Ready}
                         OR t.plan_qty IS NULL OR COALESCE(p.current_pass_qty,0) < t.plan_qty + COALESCE(p.additional_qty,0)))
            """, token);
        return changed == 1;
    }

    internal static async Task<ProductionResultAcceptedResponse> DuplicateAsync(
        RotorMonitorDbContext db, ProductionResultEvent entry, CancellationToken token)
    {
        var saved = await db.Database.SqlQuery<Receipt>($"""
            SELECT part_target_at_accept AS "TargetQty",part_pass_at_accept AS "PassQty"
            FROM production_result_events WHERE "Id"={entry.Id} AND part_pass_at_accept IS NOT NULL
            """).SingleOrDefaultAsync(token);
        var warnings = await RotorPartLookup.WarningsAsync(db, entry, token);
        if (saved == null) return new(entry.EventId, true, true, entry.AttemptNo, entry.ReceivedAt, Warnings: warnings);
        var wo = await db.WorkOrders.Where(x => x.Id == entry.WorkOrderRefId)
            .Select(x => x.WorkOrderNumber).SingleAsync(token);
        return new(entry.EventId, true, true, entry.AttemptNo, entry.ReceivedAt,
            saved.TargetQty is int target && saved.PassQty >= target ? "PART_TARGET_REACHED" : "ACCEPTED",
            wo, Normalize(entry.PartNo!), saved.PassQty, saved.TargetQty, warnings);
    }

    private sealed record Receipt(int? TargetQty, int PassQty);
}
