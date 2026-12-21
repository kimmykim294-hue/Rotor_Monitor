using RotorMonitor.Api.Production.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using Npgsql;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Infrastructure.Services;

public sealed record RetentionBatch(bool Progress, bool Finished, string? BlockedReason = null, int DeletedRows = 0);
public sealed record RetentionPreview(int DetailScopesDue, int HistoryScopesDue, int ExpiredSessions, int OldStatusEvents, int FinishedOldSpans);
public sealed record RetentionPass(bool LockAcquired, int DetailBatches, int HistoryBatches, int OperationalEvents,
    int StatusEvents, int StatusSpans, int ProcessChanges, int Sessions, string[] Blocked);

/// <summary>
/// Each batch commits independently under the same WO/machine locks as ingestion.
/// ARCHIVED plus DetailRetentionStartedAt is the durable prepare checkpoint:
/// daily totals exist before source deletion starts, and late data cannot enter those totals.
/// </summary>
public sealed partial class RetentionMaintenanceService(
    RotorMonitorDbContext db, IOptions<RetentionOptions> policy, IOptions<TimeOptions> timeOptions,
    TimeProvider clock, ILogger<RetentionMaintenanceService> logger)
{
    private int BatchSize => Math.Clamp(policy.Value.BatchSize, 1, 5000);
    private int Budget => Math.Clamp(policy.Value.MaxBatchesPerRun, 1, 100);
    private DateTimeOffset HistoryCutoff => clock.GetUtcNow().AddYears(-policy.Value.HistoryYears);

    internal static DateTimeOffset ArchiveAt(DateTimeOffset completed) =>
        completed.ToOffset(TimeSpan.FromHours(7)).AddMonths(2).ToUniversalTime();

    private IQueryable<WorkOrderProcessSummary> ExpiredProcesses(DateTimeOffset now) =>
        db.WorkOrderProcessSummaries.FromSqlInterpolated($"""
            SELECT * FROM work_order_process_summaries
            WHERE "Status"=3 AND "DetailRetentionCompletedAt" IS NOT NULL
              AND "CompletedAt" <= {now.AddYears(-1).AddDays(1)}
              AND (("CompletedAt" AT TIME ZONE 'Asia/Bangkok')+interval '1 year') AT TIME ZONE 'Asia/Bangkok' <= {now}
            """);

    private bool InArchiveWindow()
    {
        var hour=TimeZoneInfo.ConvertTime(clock.GetUtcNow(),
            TimeZoneInfo.FindSystemTimeZoneById(timeOptions.Value.PlantTimeZoneId)).Hour;
        return policy.Value.ArchiveEnabled && hour>=policy.Value.ArchiveStartHour && hour<policy.Value.ArchiveEndHour;
    }

    public async Task<RetentionPreview> PreviewAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();

        var history = HistoryCutoff;
        return new(
            await db.WorkOrderProcessSummaries.CountAsync(x => (x.Status == "COMPLETED" && x.CompletedAt != null &&
                x.PurgeAfter <= now) || (x.Status == "ARCHIVED" && x.DetailRetentionCompletedAt == null), ct),
            await ExpiredProcesses(now).CountAsync(ct),
            await db.MesSessionLeases.CountAsync(x => x.ExpiresAt <= now, ct),
            await db.MachineStatusEvents.CountAsync(x => x.OccurredAt <= history, ct),
            await db.Database.SqlQuery<long>($"SELECT count(*) AS \"Value\" FROM machine_status_spans WHERE \"EndAt\" <= {history}")
                .Select(x => (int)x).SingleAsync(ct));
    }

    public async Task<RetentionPass> RunOnceAsync(CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        var locked = false;
        var blocked = new List<string>();
        var detailBatches = 0;
        var historyBatches = 0;
        var operational = 0;
        var events = 0;
        var spans = 0;
        var changes = 0;
        var sessions = 0;
        try
        {
            locked = await db.Database.SqlQueryRaw<bool>(
                "SELECT pg_try_advisory_lock(741906,1) AS \"Value\"").SingleAsync(ct);
            if (!locked) return new(false, 0, 0, 0, 0, 0, 0, 0, []);
            var ready = await db.Database.SqlQueryRaw<bool>(
                "SELECT (\"LastId\" >= \"TargetId\") AS \"Value\" FROM work_order_group_backfill WHERE \"Id\"=1")
                .SingleAsync(ct);
            if (ready)
            {
                var now = clock.GetUtcNow();
                if (InArchiveWindow())
                {
                    var scopes = WithoutLiveProduction(db.WorkOrderProcessSummaries.AsNoTracking())
                        .Where(x => (x.Status == "COMPLETED" && x.CompletedAt != null && x.PurgeAfter <= now) ||
                            (x.Status == "ARCHIVED" && x.DetailRetentionCompletedAt == null));
                    long after=0;
                    while (detailBatches < Budget && InArchiveWindow())
                    {
                        var ids=await scopes.Where(x=>x.Id>after).OrderBy(x=>x.Id)
                            .Select(x=>x.Id).Take(Budget).ToArrayAsync(ct);
                        if (ids.Length==0) break;
                        foreach (var id in ids)
                        {
                            after=id;
                            while (detailBatches < Budget && InArchiveWindow())
                            {
                                var step=await SafeBatchAsync(()=>ArchiveDetailsBatchAsync(id,ct),blocked,ct);
                                if (!step.Progress) break;
                                detailBatches++;
                                await Task.Delay(policy.Value.ArchiveBatchDelayMs,ct);
                                if (step.Finished) break;
                            }
                            if (detailBatches>=Budget) break;
                        }
                    }
                }
                var cutoff = HistoryCutoff;
                // A missing ranking or a pending delivery on the oldest scope must not
                // starve other processes. Page the eligible IDs before taking WO locks.
                long lastScope=0;
                while (historyBatches<Budget)
                {
                    var due=await WithoutLiveProduction(ExpiredProcesses(now).AsNoTracking())
                        .Where(s=>s.Id>lastScope).OrderBy(s=>s.Id)
                        .Select(s=>new { s.Id,s.WorkOrderRefId,s.ProcessType }).Take(Budget).ToArrayAsync(ct);
                    if (due.Length==0) break;
                    foreach (var scope in due)
                    {
                        lastScope=scope.Id;
                        while (historyBatches<Budget)
                        {
                            var step=await SafeBatchAsync(()=>PurgeProcessBatchAsync(scope.WorkOrderRefId,scope.ProcessType,ct),blocked,ct);
                            if (step.Progress) historyBatches++;
                            if (step.Finished || !step.Progress) break;
                        }
                        if (historyBatches>=Budget) break;
                    }
                }
                var parents = await db.WorkOrders.AsNoTracking().Where(w => w.Status == "ARCHIVED" &&
                        w.CompletedAt <= cutoff && !db.WorkOrderProcessSummaries.Any(s => s.WorkOrderRefId == w.Id))
                    .OrderBy(x => x.CompletedAt).Select(x => x.Id).Take(Budget).ToArrayAsync(ct);
                var parentBatches = 0;
                foreach (var id in parents)
                {
                    while (parentBatches < Budget)
                    {
                        var step = await SafeBatchAsync(() => PurgeWorkOrderBatchAsync(id, ct), blocked, ct);
                        if (step.Progress) parentBatches++;
                        if (step.Finished || !step.Progress) break;
                    }
                }
                historyBatches += parentBatches;
                for (var i = 0; i < Budget; i++)
                {
                    var count = await CleanupOperationalBatchAsync(ct);
                    operational += count;
                    if (count < BatchSize) break;
                }
            }
            else blocked.Add("WO retention waits for group-history backfill.");
            for (var i = 0; i < Budget; i++)
            {
                var count = await CleanupHistoryBatchAsync(ct);
                events += count.Events; spans += count.Spans; changes += count.Changes;
                if (count.Events < BatchSize && count.Spans < BatchSize && count.Changes < BatchSize) break;
            }
            for (var i = 0; i < Budget; i++)
            {
                var count = await CleanupSessionsBatchAsync(ct);
                sessions += count;
                if (count < BatchSize) break;
            }
            return new(true, detailBatches, historyBatches, operational, events, spans, changes, sessions, blocked.ToArray());
        }
        finally
        {
            try
            {
                if (locked) await db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_unlock(741906,1)", CancellationToken.None);
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
    }

    private async Task<RetentionBatch> SafeBatchAsync(Func<Task<RetentionBatch>> action, List<string> blocked, CancellationToken ct)
    {
        try
        {
            var step = await action();
            if (step.BlockedReason != null && blocked.Count < 100) blocked.Add(step.BlockedReason);
            return step;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Retention batch rolled back; it remains eligible for retry.");
            if (blocked.Count < 100) blocked.Add(ex.GetType().Name + ": batch rolled back");
            return new(false, false, "Batch failed.");
        }
    }

    // Exclude blocked candidates before LIMIT so live machines do not indefinitely
    // occupy every slot in the worker's bounded candidate window. Recheck under locks too.
    private IQueryable<WorkOrderProcessSummary> WithoutLiveProduction(IQueryable<WorkOrderProcessSummary> query)
    {
        var live = clock.GetUtcNow().AddMinutes(-2);
        return query.Where(x => !db.MachineStates.Any(s => s.CurrentWorkOrderRefId == x.WorkOrderRefId &&
                s.Machine.ProcessType == x.ProcessType && s.LastHeartbeatAt >= live && s.Status == MachineStatus.Run) &&
            !db.MachineProcessStates.Any(s => s.CurrentWorkOrderRefId == x.WorkOrderRefId &&
                s.ProcessType == x.ProcessType && s.LastProductionSentAt >= live));
    }

    private async Task<IDbContextTransaction> BeginWorkOrderAsync(long id, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='3s'; SET LOCAL statement_timeout='60s'", ct);
            var number = await db.WorkOrders.Where(x => x.Id == id).Select(x => x.WorkOrderNumber).SingleOrDefaultAsync(ct);
            if (number != null) await ProductionConcurrency.LockWorkOrderAsync(db, number, ct);
            return tx;
        }
        catch { await tx.DisposeAsync(); throw; }
    }

    private async Task LockReferencingMachinesAsync(long id, CancellationToken ct)
    {
        var machines = await db.Machines.Where(m =>
            db.MachineStates.Any(s => s.MachineRefId == m.Id && s.CurrentWorkOrderRefId == id) ||
            db.MachineProcessStates.Any(s => s.MachineRefId == m.Id && s.CurrentWorkOrderRefId == id))
            .OrderBy(m => m.MachineId).Select(m => m.MachineId).ToArrayAsync(ct);
        foreach (var machine in machines)
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(741902,hashtext({machine}))", ct);
    }

    private async Task<bool> HasLiveProductionAsync(long id, string? process, CancellationToken ct)
    {
        var live = clock.GetUtcNow().AddMinutes(-2);
        return await db.MachineStates.AnyAsync(s => s.CurrentWorkOrderRefId == id &&
                (process == null || s.Machine.ProcessType == process) &&
                s.LastHeartbeatAt >= live && s.Status == MachineStatus.Run, ct) ||
            await db.MachineProcessStates.AnyAsync(s => s.CurrentWorkOrderRefId == id &&
                (process == null || s.ProcessType == process) && s.LastProductionSentAt >= live, ct);
    }

    private Task<bool> HasOpenIssueAsync(long id, CancellationToken ct) =>
        db.ProductionIssues.AnyAsync(i =>
            (i.WorkOrderRefId == id || i.CorrectionWorkOrderRefId == id ||
             db.ProductionIssueActions.Any(a => a.ProductionIssueId == i.Id && a.WorkOrderRefId == id)) &&
            (i.Status != "RESOLVED" || i.ResolvedAt == null), ct);

    private Task<bool> HasPendingDeliveryAsync(long id, short process, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
              SELECT FROM work_orders w WHERE w."Id"={id} AND (
                EXISTS(SELECT FROM mes_delivery_locks l WHERE l.wo=w."WorkOrderNumber" AND l.process={process})
                OR EXISTS(SELECT FROM mes_delivery d WHERE d.wo=w."WorkOrderNumber" AND d.process={process}
                    AND (d.state NOT IN (8,12,13,14,16) AND NOT mes_test_exempt(d)
                      OR EXISTS(SELECT FROM mes_route_recovery r WHERE r.result_id=d.result_id AND r.confirmed_at IS NULL)))
              )
            ) AS "Value"
            """).SingleAsync(ct);

    public async Task<RetentionBatch> ArchiveDetailsBatchAsync(long summaryId, CancellationToken ct)
    {
        if (!policy.Value.ArchiveEnabled) return new(false,false,"Archive is disabled.");
        var key = await db.WorkOrderProcessSummaries.AsNoTracking().Where(x => x.Id == summaryId)
            .Select(x => (long?)x.WorkOrderRefId).SingleOrDefaultAsync(ct);
        if (key == null) return new(false, true);
        await using var tx = await BeginWorkOrderAsync(key.Value, ct);
        var summary = await db.WorkOrderProcessSummaries.SingleOrDefaultAsync(x => x.Id == summaryId, ct);
        if (summary == null || summary.DetailRetentionCompletedAt != null) return new(false, true);
        var now = clock.GetUtcNow();
        var process = ProductionProcessValueConverter.ToCode(summary.ProcessType);
        var workOrder = await db.WorkOrders.Where(w => w.Id == key.Value).Select(w => w.WorkOrderNumber).SingleAsync(ct);
        var deliveryKey = $"mes-delivery:{workOrder}:{summary.ProcessType}";
        if (!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({deliveryKey},0)) AS \"Value\"").SingleAsync(ct))
            return new(false, false, "MES delivery in progress.");
        // Manual closure replaces MES confirmation, never the configured retention period.
        var manual = summary.CompletionSource == "MANUAL";
        var confirmed = manual || summary.Status=="ARCHIVED" ? null : await db.Database.SqlQuery<DateTimeOffset?>($"""
            SELECT mes_retention_start({key.Value},{process},{summary.CompletedAt}) AS "Value"
            """).SingleAsync(ct);
        if (!manual && summary.Status=="COMPLETED" && confirmed == null)
            return new(false, false, "Waiting for MES confirmation.");
        if (await HasOpenIssueAsync(key.Value,ct) || await HasPendingDeliveryAsync(key.Value,process,ct))
            return new(false,false,"Open issue or MES recovery.");
        if (summary.Status == "COMPLETED")
        {
            if (summary.CompletedAt is not {} completedAt ||
                ArchiveAt(completedAt)>now) return new(false,false,"Details not yet due.");
            if (await HasLiveProductionAsync(summary.WorkOrderRefId, summary.ProcessType, ct))
                return new(false, false, "WO still has live production.");
            if (!await db.Database.SqlQueryRaw<bool>(
                "SELECT (\"LastId\" >= \"TargetId\") AS \"Value\" FROM work_order_group_backfill WHERE \"Id\"=1").SingleAsync(ct))
                return new(false, false, "Waiting for group-history backfill.");
            await PrepareDailySummariesAsync(summary, now, ct);
            await ProductionArchiveStore.CaptureAsync(db,summary,workOrder,policy.Value.ArchiveChunkSize,ct);
            // Avoid holding machine heartbeat locks during compression. Recheck before publishing.
            await LockReferencingMachinesAsync(summary.WorkOrderRefId,ct);
            if (await HasLiveProductionAsync(summary.WorkOrderRefId,summary.ProcessType,ct) ||
                await HasOpenIssueAsync(key.Value,ct) || await HasPendingDeliveryAsync(key.Value,process,ct))
                return new(false,false,"Production or delivery changed while archiving.");
            summary.PurgeAfter = completedAt.ToOffset(TimeSpan.FromHours(7)).AddYears(1).ToUniversalTime();
            summary.Status = "ARCHIVED";
            summary.DetailRetentionStartedAt = now;
            summary.UpdatedAt = now;
            await db.SaveChangesAsync(ct);
            if (!await db.WorkOrderProcessSummaries.AnyAsync(x => x.WorkOrderRefId == summary.WorkOrderRefId &&
                x.Status != "ARCHIVED", ct))
            {
                var completed = await db.WorkOrderProcessSummaries.Where(x => x.WorkOrderRefId == summary.WorkOrderRefId)
                    .MaxAsync(x => x.CompletedAt, ct);
                await db.WorkOrders.Where(x => x.Id == summary.WorkOrderRefId)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "ARCHIVED")
                        .SetProperty(x => x.CompletedAt, completed).SetProperty(x => x.UpdatedAt, now), ct);
            }
        }
        else if (summary.Status != "ARCHIVED") return new(false, false, "WO is not closed.");
        summary.DetailRetentionStartedAt ??= now;
        var source = db.ProductionResultEvents.Where(x => x.WorkOrderRefId == summary.WorkOrderRefId &&
            x.ProcessType == summary.ProcessType &&
            x.Disposition == "PRODUCTION");
        var verified=await ProductionArchiveStore.NextIdsAsync(db,summary,BatchSize,ct);
        var ids=verified ?? throw new InvalidDataException("Archive checkpoint missing. Source was retained.");
        if (ids.Length==0 && await source.AnyAsync(ct))
            throw new InvalidDataException("Unverified production events remain.");
        var deleted = await DeleteResultEventsAsync(ids, ct);
        var finished = !await source.AnyAsync(ct);
        if (finished)
        {
            if (await db.SerialLatestResults.AnyAsync(x=>x.WorkOrderRefId==summary.WorkOrderRefId &&
                x.ProcessType==summary.ProcessType,ct))
                throw new InvalidDataException("Unarchived serial pointers remain.");
            summary.DetailRetentionCompletedAt = now;
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(true, finished, DeletedRows: deleted);
    }

    private async Task PrepareDailySummariesAsync(WorkOrderProcessSummary summary, DateTimeOffset now, CancellationToken ct)
    {
        var offset = TimeZoneInfo.FindSystemTimeZoneById(timeOptions.Value.PlantTimeZoneId).BaseUtcOffset.TotalHours;
        var groups = await db.ProductionResultEvents.AsNoTracking().Where(x =>
            x.WorkOrderRefId == summary.WorkOrderRefId && x.ProcessType == summary.ProcessType && x.Disposition == "PRODUCTION")
            .GroupBy(x => new { x.MachineRefId, Year=x.ResultAt.AddHours(offset).Year,
                Month=x.ResultAt.AddHours(offset).Month, Day=x.ResultAt.AddHours(offset).Day })
            .Select(g => new {
                g.Key, Pass=g.Count(x=>x.Result=="PASS"), Fail=g.Count(x=>x.Result=="FAIL"), Ng=g.Count(x=>x.Result=="NG"),
                Cycle=g.Sum(x=>x.CycleTimeSeconds >= 0 ? x.CycleTimeSeconds.Value : 0),
                Cycles=g.Count(x=>x.CycleTimeSeconds >= 0),
                Rpm=g.Sum(x=>x.BalanceDetails!.RpmRef ?? 0), Rpms=g.Count(x=>x.BalanceDetails!.RpmRef != null)
            }).ToListAsync(ct);
        var outputs = await db.SerialLatestResults.AsNoTracking().Where(x =>
            x.WorkOrderRefId == summary.WorkOrderRefId && x.ProcessType == summary.ProcessType && x.ProductionResultEvent.Result == "PASS")
            .GroupBy(x => new { x.ProductionResultEvent.MachineRefId,
                Year=x.ProductionResultEvent.ResultAt.AddHours(offset).Year,
                Month=x.ProductionResultEvent.ResultAt.AddHours(offset).Month,
                Day=x.ProductionResultEvent.ResultAt.AddHours(offset).Day })
            .Select(g => new { g.Key, Count=g.Count() }).ToDictionaryAsync(x=>x.Key,x=>x.Count,ct);
        foreach (var group in groups)
        {
            var date = new DateTime(group.Key.Year,group.Key.Month,group.Key.Day);
            var daily = await db.ProductionDailySummaries.SingleOrDefaultAsync(x =>
                x.WorkOrderRefId == summary.WorkOrderRefId && x.MachineRefId == group.Key.MachineRefId &&
                x.ProductionDate == date && x.ProcessType == summary.ProcessType,ct);
            if (daily == null)
            {
                daily = new() { WorkOrderRefId=summary.WorkOrderRefId,MachineRefId=group.Key.MachineRefId,
                    ProductionDate=date,ProcessType=summary.ProcessType };
                db.ProductionDailySummaries.Add(daily);
            }
            daily.PassAttempts=group.Pass; daily.FailAttempts=group.Fail; daily.TestFailAttempts=group.Ng;
            daily.Output=outputs.GetValueOrDefault(group.Key); daily.CycleTimeTotalSeconds=group.Cycle;
            daily.CycleTimeSamples=group.Cycles; daily.RpmTotal=group.Rpm; daily.RpmSamples=group.Rpms; daily.UpdatedAt=now;
        }
        // The WO lock prevents ingestion between aggregation and this conservation check.
        var rawCount = await db.ProductionResultEvents.CountAsync(x => x.WorkOrderRefId == summary.WorkOrderRefId &&
            x.ProcessType == summary.ProcessType && x.Disposition == "PRODUCTION",ct);
        if (groups.Sum(x=>x.Pass+x.Fail+x.Ng) != rawCount)
            throw new InvalidOperationException("Daily summary conservation check failed.");
        if (rawCount != summary.PassAttemptQty + summary.FailAttemptQty + summary.TestFailAttemptQty ||
            groups.Sum(x => x.Pass) != summary.PassAttemptQty ||
            groups.Sum(x => x.Fail) != summary.FailAttemptQty ||
            groups.Sum(x => x.Ng) != summary.TestFailAttemptQty ||
            outputs.Values.Sum() != summary.CurrentPassQty)
            throw new InvalidOperationException("Source totals disagree with the WO summary; retention stopped without deleting source data.");
    }

    public async Task<RetentionBatch> PurgeProcessBatchAsync(long id, string process, CancellationToken ct)
    {
        await using var tx = await BeginWorkOrderAsync(id,ct);
        var summaries = await db.WorkOrderProcessSummaries.Where(x=>x.WorkOrderRefId==id && x.ProcessType==process).ToListAsync(ct);
        if (summaries.Count==0) return new(false,true);
        var now=clock.GetUtcNow();
        if (summaries.Any(x=>x.Status!="ARCHIVED" || x.CompletedAt==null ||
            x.CompletedAt.Value.ToOffset(TimeSpan.FromHours(7)).AddYears(1)>now ||
            x.DetailRetentionCompletedAt==null))
            return new(false,false,"Process history is not yet due.");
        await LockReferencingMachinesAsync(id,ct);
        if (await HasLiveProductionAsync(id,process,ct)) return new(false,false,"WO still has live production.");
        if (await HasOpenIssueAsync(id,ct)) return new(false,false,"WO is referenced by an unresolved issue.");
        var number=await db.WorkOrders.Where(w=>w.Id==id).Select(w=>w.WorkOrderNumber).SingleAsync(ct);
        var deliveryKey=$"mes-delivery:{number}:{process}";
        if(!await db.Database.SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtextextended({deliveryKey},0)) AS \"Value\"").SingleAsync(ct)
            || await HasPendingDeliveryAsync(id,ProductionProcessValueConverter.ToCode(process),ct))
            return new(false,false,"Pending MES work.");
        var code=ProductionProcessValueConverter.ToCode(process);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM operator_hourly_summaries h
                WHERE h."WorkOrderRefId"={id} AND h."ProcessType"={code}
                  AND h."OperatorId"<>{OperatorHourlySummaryService.UnassignedOperator}
                  AND NOT EXISTS(SELECT FROM ranking_rounds r WHERE r.process={code}
                    AND r.month_start=date_trunc('month',h."BucketStart" AT TIME ZONE 'Asia/Bangkok')::date)
            ) AS "Value"
            """).SingleAsync(ct))
            return new(false,false,$"Waiting for a ranking snapshot for {number}/{process}.");
        if (await db.ProductionResultEvents.AnyAsync(x=>x.WorkOrderRefId==id && x.ProcessType==process &&
            x.Disposition!="PRODUCTION" && x.ReceivedAt>=now.AddDays(-policy.Value.OperationalEventDays),ct))
            return new(false,false,"Recent operational events are still retained.");
        var sourceIds=await db.ProductionResultEvents.Where(x=>x.WorkOrderRefId==id && x.ProcessType==process)
            .OrderBy(x=>x.Id).Select(x=>x.Id).Take(BatchSize).ToArrayAsync(ct);
        var deleted=await DeleteResultEventsAsync(sourceIds,ct);
        if(deleted>0){await tx.CommitAsync(ct);return new(true,false,DeletedRows:deleted);}
        var otherProcess=await db.WorkOrderProcessSummaries.AnyAsync(x=>x.WorkOrderRefId==id && x.ProcessType!=process,ct);
        Func<Task<int>>[] removals = [
            ()=>DeleteIdsAsync(db.ProductionIssues,db.ProductionIssues.Where(x=>x.WorkOrderRefId==id &&
                x.Status=="RESOLVED" && x.ResolvedAt!=null &&
                (x.ProcessType==process || (x.ProcessType==null && !otherProcess))).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.ProductionDailySummaries,db.ProductionDailySummaries.Where(x=>x.WorkOrderRefId==id && x.ProcessType==process).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.ProductionHourlySummaries,db.ProductionHourlySummaries.Where(x=>x.WorkOrderRefId==id && x.ProcessType==process).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.OperatorHourlySummaries,db.OperatorHourlySummaries.Where(x=>x.WorkOrderRefId==id && x.ProcessType==process).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.MachineProductionRuns,db.MachineProductionRuns.Where(x=>x.WorkOrderRefId==id && x.ProcessType==process).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.MachineActivityEvents,db.MachineActivityEvents.Where(x=>x.WorkOrderRefId==id && x.ProcessType==process).Select(x=>x.Id),ct),
            ()=>DeleteGroupRowsAsync("work_order_group_serials",id,process,ct),
            ()=>DeleteGroupRowsAsync("work_order_group_machines",id,process,ct),
            ()=>DeleteGroupRowsAsync("work_order_groups",id,process,ct)
        ];
        foreach(var remove in removals)
        {
            var count=await remove();
            if(count>0){await tx.CommitAsync(ct);return new(true,false,DeletedRows:count);}
        }
        // Detach only this process's stale assignment, never its machine/status history.
        await db.MachineProcessStates.Where(x=>x.CurrentWorkOrderRefId==id && x.ProcessType==process)
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.CurrentWorkOrderRefId,(long?)null),ct);
        await db.MachineStates.Where(x=>x.CurrentWorkOrderRefId==id && x.Machine.ProcessType==process)
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.CurrentWorkOrderRefId,(long?)null),ct);
        var wo=await db.WorkOrders.SingleAsync(x=>x.Id==id,ct);
        wo.PurgedProcessMask |= ProductionProcessValueConverter.ToCode(process);
        db.WorkOrderProcessSummaries.RemoveRange(summaries);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(true,true,DeletedRows:summaries.Count);
    }

    public async Task<RetentionBatch> PurgeWorkOrderBatchAsync(long id,CancellationToken ct)
    {
        await using var tx=await BeginWorkOrderAsync(id,ct);
        var wo=await db.WorkOrders.SingleOrDefaultAsync(x=>x.Id==id,ct);
        if(wo==null)return new(false,true);
        if(wo.Status!="ARCHIVED" || wo.CompletedAt==null || wo.CompletedAt>HistoryCutoff ||
            wo.LastResultAt>HistoryCutoff || await db.WorkOrderProcessSummaries.AnyAsync(x=>x.WorkOrderRefId==id,ct))
            return new(false,false,"Shared WO data waits for every process.");
        await LockReferencingMachinesAsync(id,ct);
        if(await HasLiveProductionAsync(id,null,ct) || await HasOpenIssueAsync(id,ct))
            return new(false,false,"WO is still in use.");
        var sourceIds=await db.ProductionResultEvents.Where(x=>x.WorkOrderRefId==id)
            .OrderBy(x=>x.Id).Select(x=>x.Id).Take(BatchSize).ToArrayAsync(ct);
        var deleted=await DeleteResultEventsAsync(sourceIds,ct);
        if(deleted>0){await tx.CommitAsync(ct);return new(true,false,DeletedRows:deleted);}
        Func<Task<int>>[] removals = [
            ()=>DeleteIdsAsync(db.ProductionIssues,db.ProductionIssues.Where(x=>x.WorkOrderRefId==id && x.Status=="RESOLVED" && x.ResolvedAt!=null).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.WorkOrderProductionScopes,db.WorkOrderProductionScopes.Where(x=>x.WorkOrderRefId==id).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.MachineActivityEvents,db.MachineActivityEvents.Where(x=>x.WorkOrderRefId==id).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.MachineProductionRuns,db.MachineProductionRuns.Where(x=>x.WorkOrderRefId==id).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.ProductionDailySummaries,db.ProductionDailySummaries.Where(x=>x.WorkOrderRefId==id).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.ProductionHourlySummaries,db.ProductionHourlySummaries.Where(x=>x.WorkOrderRefId==id).Select(x=>x.Id),ct),
            ()=>DeleteIdsAsync(db.OperatorHourlySummaries,db.OperatorHourlySummaries.Where(x=>x.WorkOrderRefId==id).Select(x=>x.Id),ct),
            ()=>DeleteGroupRowsAsync("work_order_group_serials",id,null,ct),
            ()=>DeleteGroupRowsAsync("work_order_group_machines",id,null,ct),
            ()=>DeleteGroupRowsAsync("work_order_groups",id,null,ct)
        ];
        foreach(var remove in removals)
        {
            var count=await remove();
            if(count>0){await tx.CommitAsync(ct);return new(true,false,DeletedRows:count);}
        }
        // References owned by other WOs survive; only their expired WO links are cleared.
        await db.MachineActivityEvents.Where(x=>x.PreviousWorkOrderRefId==id)
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.PreviousWorkOrderRefId,(long?)null),ct);
        await db.ProductionIssues.Where(x=>x.CorrectionWorkOrderRefId==id && x.Status=="RESOLVED")
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.CorrectionWorkOrderRefId,(long?)null)
                .SetProperty(x=>x.CorrectionWorkOrder,(string?)null),ct);
        await db.ProductionIssueActions.Where(x=>x.WorkOrderRefId==id)
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.WorkOrderRefId,(long?)null).SetProperty(x=>x.WorkOrder,(string?)null),ct);
        await db.MachineStates.Where(x=>x.CurrentWorkOrderRefId==id)
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.CurrentWorkOrderRefId,(long?)null),ct);
        await db.MachineProcessStates.Where(x=>x.CurrentWorkOrderRefId==id)
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.CurrentWorkOrderRefId,(long?)null),ct);
        db.WorkOrders.Remove(wo);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(true,true,DeletedRows:1);
    }

    private async Task<int> DeleteResultEventsAsync(long[] ids,CancellationToken ct)
    {
        if(ids.Length==0)return 0;
        await db.SerialLatestResults.Where(x=>ids.Contains(x.ProductionResultEventId)).ExecuteDeleteAsync(ct);
        return await db.ProductionResultEvents.Where(x=>ids.Contains(x.Id)).ExecuteDeleteAsync(ct);
    }

    private async Task<int> DeleteIdsAsync<T>(DbSet<T> set,IQueryable<long> query,CancellationToken ct) where T:class
    {
        var ids=await query.OrderBy(x=>x).Take(BatchSize).ToArrayAsync(ct);
        return ids.Length==0 ? 0 : await set.Where(x=>ids.Contains(EF.Property<long>(x,"Id"))).ExecuteDeleteAsync(ct);
    }

    private Task<int> DeleteGroupRowsAsync(string table,long id,string? process,CancellationToken ct)
    {
        if(table is not ("work_order_group_serials" or "work_order_group_machines" or "work_order_groups"))
            throw new ArgumentOutOfRangeException(nameof(table));
        var sql=$"DELETE FROM {table} WHERE ctid IN (SELECT ctid FROM {table} WHERE \"WorkOrderRefId\"=@wo" +
            (process==null ? "" : " AND \"ProcessType\"=@process") + " LIMIT @batch)";
        var parameters=new List<object>{new NpgsqlParameter("wo",id),new NpgsqlParameter("batch",BatchSize)};
        if(process!=null)parameters.Add(new NpgsqlParameter("process",ProductionProcessValueConverter.ToCode(process)));
        return db.Database.ExecuteSqlRawAsync(sql,parameters,ct);
    }

    private async Task<int> CleanupOperationalBatchAsync(CancellationToken ct)
    {
        var cutoff=clock.GetUtcNow().AddDays(-policy.Value.OperationalEventDays);
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var ids=await db.ProductionResultEvents.Where(x=>
                (x.Disposition=="WO_OR_LINE_REJECTED" || x.Disposition=="ARCHIVED_LATE") && x.ReceivedAt<cutoff)
            .OrderBy(x=>x.Id).Select(x=>x.Id).Take(BatchSize).ToArrayAsync(ct);
        var count=await DeleteResultEventsAsync(ids,ct);
        await tx.CommitAsync(ct);
        return count;
    }

    public Task<int> CleanupSessionsBatchAsync(CancellationToken ct)
    {
        var now=clock.GetUtcNow();
        return DeleteIdsAsync(db.MesSessionLeases,db.MesSessionLeases.Where(x=>x.ExpiresAt<=now).Select(x=>x.Id),ct);
    }

    public async Task<(int Events,int Spans,int Changes)> CleanupHistoryBatchAsync(CancellationToken ct)
    {
        var cutoff=HistoryCutoff;
        var events=await DeleteIdsAsync(db.MachineStatusEvents,db.MachineStatusEvents.Where(x=>x.OccurredAt<=cutoff).Select(x=>x.Id),ct);
        var spans=await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM machine_status_spans WHERE "Id" IN (
                SELECT "Id" FROM machine_status_spans WHERE "EndAt"<={cutoff} ORDER BY "EndAt","Id" LIMIT {BatchSize})
            """,ct);
        // Preserve the last transition before the cutoff for each machine. It defines
        // the process in effect at the first retained graph timestamp.
        var old=db.MachineProcessChanges.Where(x=>x.ChangedAt<cutoff &&
            db.MachineProcessChanges.Any(next=>next.MachineRefId==x.MachineRefId && next.ChangedAt<cutoff &&
                (next.ChangedAt>x.ChangedAt || (next.ChangedAt==x.ChangedAt && next.Id>x.Id))));
        var changes=await DeleteIdsAsync(db.MachineProcessChanges,old.Select(x=>x.Id),ct);
        return(events,spans,changes);
    }
}
