using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;

namespace RotorMonitor.Api.Services;

public sealed class RetentionWorker(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<RetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await PurgeExpiredWorkOrdersAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "The retention job failed and will retry on its next schedule.");
            }
            try
            {
                if (!await timer.WaitForNextTickAsync(stoppingToken)) break;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    private async Task PurgeExpiredWorkOrdersAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RotorMonitorDbContext>();
        var timeOptions = scope.ServiceProvider.GetRequiredService<IOptions<TimeOptions>>().Value;
        var retentionOptions = scope.ServiceProvider.GetRequiredService<IOptions<RetentionOptions>>().Value;
        var plantOffsetHours = TimeZoneInfo.FindSystemTimeZoneById(timeOptions.PlantTimeZoneId)
            .BaseUtcOffset.TotalHours;
        var now = timeProvider.GetUtcNow();
        // Do not delete source history before the resumable group projection has consumed it.
        var groupHistoryReady = await db.Database.SqlQueryRaw<bool>(
            "SELECT (\"LastId\" >= \"TargetId\") AS \"Value\" FROM work_order_group_backfill WHERE \"Id\" = 1")
            .SingleAsync(cancellationToken);
        if (!groupHistoryReady) return;
        var expired = await db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord)
            .Where(x => x.Status == "COMPLETED" && x.PurgeAfter != null && x.PurgeAfter <= now)
            .OrderBy(x => x.PurgeAfter)
            .Select(x => new { WorkOrder = x.WorkOrderRecord!.WorkOrderNumber, x.ProcessType, x.OperationCode })
            .Take(100)
            .ToListAsync(cancellationToken);

        foreach (var itemScope in expired)
        {
            var workOrder = itemScope.WorkOrder;
            var processType = itemScope.ProcessType;
            var operationCode = itemScope.OperationCode;
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            await ProductionConcurrency.LockWorkOrderAsync(db, workOrder, cancellationToken);
            // Candidate selection happened before the lock; eligibility may have changed.
            var summary = await db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).SingleOrDefaultAsync(
                x => x.WorkOrderRecord!.WorkOrderNumber == workOrder && x.ProcessType == processType &&
                    x.OperationCode == operationCode, cancellationToken);
            if (summary is null || summary.Status != "COMPLETED" ||
                summary.PurgeAfter is null || summary.PurgeAfter > now)
                continue;
            var eventSummaries = await db.ProductionResultEvents.AsNoTracking()
                .Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder && x.ProcessType == processType &&
                    x.OperationCode == operationCode && x.Disposition == "PRODUCTION")
                .GroupBy(x => new
                {
                    Year = x.ResultAt.AddHours(plantOffsetHours).Year,
                    Month = x.ResultAt.AddHours(plantOffsetHours).Month,
                    Day = x.ResultAt.AddHours(plantOffsetHours).Day,
                    MachineId = x.Machine!.MachineId,
                    x.ProcessType,
                    x.OperationCode
                })
                .Select(g => new
                {
                    g.Key.Year,
                    g.Key.Month,
                    g.Key.Day,
                    g.Key.MachineId,
                    g.Key.ProcessType,
                    g.Key.OperationCode,
                    PassAttempts = g.Count(x => x.Result == "PASS"),
                    FailAttempts = g.Count(x => x.Result == "FAIL"),
                    TestFailAttempts = g.Count(x => x.Result == "NG"),
                    CycleTimeTotalSeconds = g.Sum(x => x.CycleTimeSeconds >= 0 ? x.CycleTimeSeconds.Value : 0),
                    CycleTimeSamples = g.Count(x => x.CycleTimeSeconds >= 0),
                    RpmTotal = g.Sum(x => x.BalanceDetails!.RpmRef ?? 0),
                    RpmSamples = g.Count(x => x.BalanceDetails!.RpmRef != null)
                }).ToListAsync(cancellationToken);
            var outputs = await db.SerialLatestResults.AsNoTracking()
                .Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder && x.ProcessType == processType &&
                    x.OperationCode == operationCode && x.ProductionResultEvent.Result == "PASS")
                .GroupBy(x => new
                {
                    Year = x.ProductionResultEvent.ResultAt.AddHours(plantOffsetHours).Year,
                    Month = x.ProductionResultEvent.ResultAt.AddHours(plantOffsetHours).Month,
                    Day = x.ProductionResultEvent.ResultAt.AddHours(plantOffsetHours).Day,
                    MachineId = x.ProductionResultEvent.Machine!.MachineId,
                    x.ProcessType,
                    x.OperationCode
                })
                .Select(g => new
                {
                    g.Key.Year,
                    g.Key.Month,
                    g.Key.Day,
                    g.Key.MachineId,
                    g.Key.ProcessType,
                    g.Key.OperationCode,
                    Output = g.Count()
                }).ToDictionaryAsync(
                    x => (x.Year, x.Month, x.Day, x.MachineId, x.ProcessType, x.OperationCode),
                    x => x.Output,
                    cancellationToken);

            foreach (var item in eventSummaries)
            {
                var productionDate = new DateTime(item.Year, item.Month, item.Day);
                var refs = await (from machine in db.Machines
                    from order in db.WorkOrders
                    where machine.MachineId == item.MachineId && order.WorkOrderNumber == workOrder
                    select new { MachineRefId = machine.Id, WorkOrderRefId = order.Id })
                    .SingleAsync(cancellationToken);
                var dailySummary = await db.ProductionDailySummaries.SingleOrDefaultAsync(x =>
                    x.ProductionDate == productionDate && x.MachineRefId == refs.MachineRefId &&
                    x.WorkOrderRefId == refs.WorkOrderRefId && x.ProcessType == item.ProcessType &&
                    x.OperationCode == item.OperationCode, cancellationToken);
                dailySummary ??= new ProductionDailySummary
                {
                    ProductionDate = productionDate,
                    MachineRefId = refs.MachineRefId,
                    WorkOrderRefId = refs.WorkOrderRefId,
                    ProcessType = item.ProcessType,
                    OperationCode = item.OperationCode
                };
                if (dailySummary.MachineRefId == 0) dailySummary.MachineRefId = refs.MachineRefId;
                if (dailySummary.WorkOrderRefId == 0) dailySummary.WorkOrderRefId = refs.WorkOrderRefId;
                if (dailySummary.Id == 0) db.ProductionDailySummaries.Add(dailySummary);
                dailySummary.PassAttempts = item.PassAttempts;
                dailySummary.FailAttempts = item.FailAttempts;
                dailySummary.TestFailAttempts = item.TestFailAttempts;
                dailySummary.Output = outputs.GetValueOrDefault((item.Year, item.Month, item.Day,
                    item.MachineId, item.ProcessType, item.OperationCode));
                dailySummary.CycleTimeTotalSeconds = item.CycleTimeTotalSeconds;
                dailySummary.CycleTimeSamples = item.CycleTimeSamples;
                dailySummary.RpmTotal = item.RpmTotal;
                dailySummary.RpmSamples = item.RpmSamples;
                dailySummary.UpdatedAt = now;
            }
            await db.SaveChangesAsync(cancellationToken);
            await db.SerialLatestResults.Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder &&
                x.ProcessType == processType && x.OperationCode == operationCode)
                .ExecuteDeleteAsync(cancellationToken);
            await db.ProductionResultEvents.Where(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder &&
                x.ProcessType == processType && x.OperationCode == operationCode)
                .ExecuteDeleteAsync(cancellationToken);
            await db.ProductionHourlySummaries.Where(x => x.WorkOrderRecord.WorkOrderNumber == workOrder &&
                x.ProcessType == processType && x.OperationCode == operationCode)
                .ExecuteDeleteAsync(cancellationToken);

            summary.Status = "ARCHIVED";
            summary.UpdatedAt = now;
            if (!await db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).AsNoTracking().AnyAsync(x => x.WorkOrderRecord!.WorkOrderNumber == workOrder &&
                x.Id != summary.Id && x.Status != "ARCHIVED", cancellationToken))
            {
                var parent = await db.WorkOrders.SingleAsync(x => x.WorkOrderNumber == workOrder, cancellationToken);
                parent.Status = "ARCHIVED";
                parent.UpdatedAt = now;
            }
            await db.SaveChangesAsync(cancellationToken);
            if (!await db.WorkOrderProcessSummaries.Include(x => x.WorkOrderRecord).AsNoTracking().AnyAsync(x =>
                    x.WorkOrderRecord!.WorkOrderNumber == workOrder && x.ProcessType == processType && x.Status != "ARCHIVED", cancellationToken))
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DELETE FROM work_order_group_serials WHERE "WorkOrderRefId" =
                        (SELECT "Id" FROM work_orders WHERE "WorkOrderNumber" = {workOrder})
                        AND "ProcessType" = {ProductionProcessValueConverter.ToCode(processType)}
                    """, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            logger.LogInformation("Archived expired work order {WorkOrder}.", workOrder);
        }

        // Operational events are excluded from production summaries. Keep their
        // incident snapshots while bounding raw operational-event growth.
        var operationalCutoff = now.AddDays(-Math.Max(1, retentionOptions.OperationalEventDays));
        for (var batch = 0; batch < 10; batch++)
        {
            var oldOperationalIds = await db.ProductionResultEvents.AsNoTracking()
                .Where(x => (x.Disposition == ProductionIssueService.RejectedDisposition ||
                    x.Disposition == ProductionIssueService.ArchivedLateDisposition) &&
                    x.ReceivedAt < operationalCutoff)
                .OrderBy(x => x.Id).Select(x => x.Id).Take(1000).ToListAsync(cancellationToken);
            if (oldOperationalIds.Count == 0) break;
            await db.ProductionResultEvents.Where(x => oldOperationalIds.Contains(x.Id))
                .ExecuteDeleteAsync(cancellationToken);
            if (oldOperationalIds.Count < 1000) break;
        }
    }
}
