using RotorMonitor.Api.Infrastructure.Services;
using RotorMonitor.Api.MES.Services;
using RotorMonitor.Api.Monitoring.Services;
using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Planning.Services;

public sealed class PlanningPreparationWorker(IServiceScopeFactory scopes, IOptions<PlanningOptions> options,
    SystemJobMonitor monitor, TimeProvider clock) : BackgroundService
{
    private const string Job = "planning-preparation";
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await scopes.WaitForSchemaAsync(stoppingToken);
        if (!options.Value.Enabled) { await monitor.WaitingAsync(Job, _instance, stoppingToken); return; }
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                await monitor.StartedAsync(Job, _instance, stoppingToken);
                await using var pulse = monitor.Pulse(Job, _instance, stoppingToken);
                var processed = await RunBatchAsync(stoppingToken);
                await monitor.SucceededAsync(Job, _instance, processed, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                await monitor.FailedAsync(Job, _instance, exception, CancellationToken.None);
                try { await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken); }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            }
        } while (await WaitAsync(timer, stoppingToken));
    }

    private async Task<int> RunBatchAsync(CancellationToken token)
    {
        long[] ids;
        StoredMesSession? session;
        await using (var scope = scopes.CreateWorkerAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
            var now = clock.GetUtcNow();
            var expirationDays = Math.Max(1, options.Value.IncompleteExpirationDays);
            var expiresBefore = now.AddDays(-expirationDays);
            var expirationMessage = $"Planning preparation expired after {expirationDays} days without production.";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE planning_schedules p
                SET "PreparationStatus"='EXPIRED_UNUSED',"ExpiredAt"={now},"NextRetryAt"=NULL,
                    "LastError"={expirationMessage}
                WHERE p."PreparationStatus" IN ('WAITING_TARGET','PARTS_READY','DISCOVERED','PREPARING',
                    'AUTH_REQUIRED','RETRY_PENDING','NEEDS_REVIEW','WORK_NOT_OPENED')
                  AND p."DpsStartDate" < {expiresBefore}
                  AND NOT EXISTS (
                      SELECT 1 FROM production_result_events e
                      JOIN work_orders w ON w."Id"=e."WorkOrderRefId"
                      WHERE w."WorkOrderNumber"=p."WorkOrderNumber")
                """, token);
            await db.PlanningSchedules
                .Where(x => x.SourceType == "PLANNING" && x.PreparationStatus == "READY" &&
                            x.DpsStartDate < now)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(x => x.PreparationStatus, "OVERDUE_WAITING"), token);
            await CleanupClosedSchedulesAsync(db, now, token);
            await db.PlanningScheduleReceipts.Where(x => x.PurgeAfter <= now)
                .ExecuteDeleteAsync(token);
            ids = await db.PlanningSchedules.AsNoTracking()
                .Where(x => (x.PreparationStatus == "WAITING_TARGET" || x.PreparationStatus == "DISCOVERED" || x.PreparationStatus == "RETRY_PENDING" ||
                             x.PreparationStatus == "AUTH_REQUIRED" || x.PreparationStatus == "PARTS_READY" ||
                             x.PreparationStatus == "PREPARING") &&
                            (x.NextRetryAt == null || x.NextRetryAt <= now))
                .OrderBy(x => x.DpsStartDate).ThenBy(x => x.Id)
                .Select(x => x.Id).Take(options.Value.PreparationBatchSize).ToArrayAsync(token);
            session = await scope.ServiceProvider.GetRequiredService<MesSessionStore>().GetLatestActiveAsync(token);
        }
        if (ids.Length == 0 || session?.AccessToken is null) return 0;
        var completed = 0;
        await Parallel.ForEachAsync(ids, new ParallelOptions
        {
            MaxDegreeOfParallelism = options.Value.PreparationParallelism,
            CancellationToken = token
        }, async (id, itemToken) =>
        {
            await using var scope = scopes.CreateWorkerAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<PlanningPreparationService>()
                .PrepareAsync(id, session, itemToken)) Interlocked.Increment(ref completed);
        });
        return completed;
    }

    private async Task CleanupClosedSchedulesAsync(RotorMonitorDbContext db, DateTimeOffset now,
        CancellationToken token)
    {
        var cutoff = now.AddDays(-Math.Max(1, options.Value.ReadyUnusedRetentionDays));
        var candidates = await db.PlanningSchedules.AsNoTracking()
            .Where(x => x.SourceType == "PLANNING" &&
                        (x.PreparationStatus == "READY" || x.PreparationStatus == "OVERDUE_WAITING" ||
                         x.PreparationStatus == "CLOSED" || x.PreparationStatus == "EXPIRED_UNUSED") &&
                        x.DpsStartDate <= cutoff)
            .OrderBy(x => x.DpsStartDate).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.SourceScheduleId, x.WorkOrderNumber, x.WorkOrderRefId,
                x.SourceUpdatedAt, x.PartTargetsReady, x.Model, x.LineCode, x.RouteCode, x.DpsStartDate })
            .Take(options.Value.CleanupBatchSize).ToArrayAsync(token);

        foreach (var candidate in candidates)
        {
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await ProductionConcurrency.LockWorkOrderAsync(db, candidate.WorkOrderNumber, token);
            var hasProduction = candidate.WorkOrderRefId.HasValue &&
                await db.ProductionResultEvents.AsNoTracking()
                    .AnyAsync(x => x.WorkOrderRefId == candidate.WorkOrderRefId.Value, token);
            if (hasProduction)
            {
                await transaction.CommitAsync(token);
                continue;
            }

            var deleted = await db.PlanningSchedules.Where(x => x.Id == candidate.Id &&
                    (x.PreparationStatus == "READY" || x.PreparationStatus == "OVERDUE_WAITING" ||
                     x.PreparationStatus == "CLOSED" || x.PreparationStatus == "EXPIRED_UNUSED"))
                .ExecuteDeleteAsync(token);
            if (deleted == 0)
            {
                await transaction.CommitAsync(token);
                continue;
            }

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO planning_schedule_receipts
                    ("SourceScheduleId","WorkOrderRefId","WorkOrderNumber","Outcome","RevisionFingerprint",
                     "SourceUpdatedAt","ClosedAt","PurgeAfter")
                VALUES ({candidate.SourceScheduleId},{candidate.WorkOrderRefId},{candidate.WorkOrderNumber},
                    {(candidate.PartTargetsReady ? PlanningScheduleReceiptOutcomes.ExpiredUnused : PlanningScheduleReceiptOutcomes.ExpiredIncomplete)},
                    {PlanningRevisionFingerprint.Create(candidate.SourceScheduleId, candidate.DpsStartDate,
                        candidate.RouteCode, candidate.Model, candidate.LineCode)},
                    {candidate.SourceUpdatedAt},{now},{now.AddDays(options.Value.ReceiptRetentionDays)})
                ON CONFLICT ("SourceScheduleId") DO UPDATE SET
                    "WorkOrderRefId"=EXCLUDED."WorkOrderRefId","Outcome"=EXCLUDED."Outcome",
                    "RevisionFingerprint"=EXCLUDED."RevisionFingerprint",
                    "SourceUpdatedAt"=GREATEST(
                        planning_schedule_receipts."SourceUpdatedAt",EXCLUDED."SourceUpdatedAt"),
                    "ClosedAt"=EXCLUDED."ClosedAt","PurgeAfter"=EXCLUDED."PurgeAfter"
                """, token);

            if (candidate.WorkOrderRefId.HasValue)
            {
                // Prepared planning WOs have no operational references before their first result.
                // Cascades remove their local part-target/catalog projections. If another subsystem
                // has referenced the WO, the restrictive FK intentionally preserves it.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM work_orders w WHERE w."Id"={candidate.WorkOrderRefId.Value}
                      AND w."FirstResultAt" IS NULL
                      AND NOT EXISTS (SELECT 1 FROM production_result_events e WHERE e."WorkOrderRefId"=w."Id")
                      AND NOT EXISTS (SELECT 1 FROM model_profiles p WHERE p.source_work_order_id=w."Id")
                      AND NOT EXISTS (SELECT 1 FROM machine_states s WHERE s."CurrentWorkOrderRefId"=w."Id")
                      AND NOT EXISTS (SELECT 1 FROM machine_process_states s WHERE s."CurrentWorkOrderRefId"=w."Id")
                    """, token);
            }
            await transaction.CommitAsync(token);
        }
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken token)
    {
        try { return await timer.WaitForNextTickAsync(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
    }
}
