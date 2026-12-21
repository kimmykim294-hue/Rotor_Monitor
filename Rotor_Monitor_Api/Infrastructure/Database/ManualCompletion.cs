using RotorMonitor.Api.Planning.Services;
using Microsoft.EntityFrameworkCore;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Extensions;
using System.Security.Claims;

namespace RotorMonitor.Api.Infrastructure.Services;

public sealed record ManualCloseRequest(string ProcessType, DateTimeOffset ExpectedUpdatedAt, string Note);

public sealed partial class RetentionMaintenanceService
{
    public async Task<IResult> CloseProcessAsync(string workOrder, ManualCloseRequest input, ClaimsPrincipal user,
        WorkOrderCompletionNotifier notifier, CancellationToken ct)
    {
        var actor = UserIdentity.Actor(user);
        if (!AdminAccess.IsAdmin(user) || string.IsNullOrWhiteSpace(actor)) return Results.Forbid();
        var note = input.Note?.Trim();
        var process = input.ProcessType;
        if (!ProductionProcesses.All.Contains(process) || input.ExpectedUpdatedAt == default ||
            note is null || note.Length is < 8 or > 1000 || string.IsNullOrWhiteSpace(workOrder))
            return Results.BadRequest(new { error = "Specify the process, version and a reason of 8–1000 characters." });

        var orderId = await db.WorkOrders.Where(w => w.WorkOrderNumber == workOrder)
            .Select(w => (long?)w.Id).SingleOrDefaultAsync(ct);
        if (orderId == null) return Results.NotFound();
        await using var tx = await BeginWorkOrderAsync(orderId.Value, ct);
        var summary = await db.WorkOrderProcessSummaries.AsNoTracking().SingleOrDefaultAsync(s =>
            s.WorkOrderRefId == orderId && s.ProcessType == process, ct);
        if (summary == null || summary.Status != "ACTIVE" || summary.UpdatedAt != input.ExpectedUpdatedAt)
            return Results.Conflict(new { error = "The order changed or closed. Refresh before trying again." });

        var key = $"mes-delivery:{workOrder}:{process}";
        if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({key},0)) AS \"Value\"").SingleAsync(ct))
            return Results.Conflict(new { error = "MES is processing this order. Wait for the current request to finish." });
        await LockReferencingMachinesAsync(orderId.Value, ct);
        var now = clock.GetUtcNow();
        var retentionDueAt = now.AddDays(policy.Value.CompletedWorkOrderDays);
        var cutoff = now - MachineStatus.HeartbeatTimeout;
        if (await db.MachineStates.AnyAsync(m => m.CurrentWorkOrderRefId == orderId &&
            m.Machine.ProcessType == process && m.LastHeartbeatAt >= cutoff && m.Status != MachineStatus.Offline, ct) ||
            await HasLiveProductionAsync(orderId.Value, process, ct))
            return Results.Conflict(new { error = "An assigned machine is online or has sent production in the last two minutes." });

        var code = ProductionProcessValueConverter.ToCode(process);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE work_order_process_summaries SET "Status"=2,"CompletionSource"={CompletionSourceValueConverter.ToCode("MANUAL")},
                "CompletedBy"={actor},"CompletionNote"={note},"CompletedAt"={now},"UpdatedAt"={now},
                "PurgeAfter"={retentionDueAt},mes_retention_delay=NULL
            WHERE "Id"={summary.Id} AND "Status"=1 AND "UpdatedAt"={input.ExpectedUpdatedAt.ToUniversalTime()}
            """,ct);
        if (changed != 1) return Results.Conflict(new { error="The order changed. Refresh before closing." });
        if (process == ProductionProcesses.ActiveBalance)
            await db.WorkOrders.Where(w => w.Id == orderId && w.Status == "ACTIVE")
                .ExecuteUpdateAsync(u => u.SetProperty(w=>w.Status,"COMPLETED").SetProperty(w=>w.CompletedAt,now)
                    .SetProperty(w=>w.PurgeAfter,retentionDueAt).SetProperty(w=>w.UpdatedAt,now),ct);

        // Keep receipts, attempts and delivery history. Never turn a cancellation into a sent piece.
        var cancelled = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE mes_delivery SET state=mes_delivery_state_code('MANUAL_CANCELLED'),
                detail='Cancelled by manual WO closure',updated_at=now(),next_retry_at=NULL
            WHERE wo={workOrder} AND process={code} AND state IN (1,2,3,4,5,6,7,9,10,11)
            """,ct);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM mes_delivery WHERE wo={workOrder} AND process={code}
                AND state IN (1,2,3,4,5,6,7,9,10,11)) AS "Value"
            """).SingleAsync(ct))
            return Results.Conflict(new { error="Some deliveries could not be cancelled. No changes were committed." });
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM mes_delivery_locks WHERE wo={workOrder} AND process={code}",ct);
        await tx.CommitAsync(ct);
        logger.LogInformation("Manual closure {Order}/{Process} by {Actor}, {Count} MES cancellations",workOrder,process,actor,cancelled);
        await notifier.NotifyAsync(workOrder,process,summary.CurrentPassQty,now,completionSource:"MANUAL");
        return Results.Ok(new { workOrder,processType=process, cancelled, completedAt=now, retentionDueAt });
    }
}
