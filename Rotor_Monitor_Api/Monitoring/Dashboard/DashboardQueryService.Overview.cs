using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Validation;

namespace RotorMonitor.Api.Monitoring.Services;

public sealed partial class DashboardQueryService
{
    public async Task<object> GetOverviewAsync(CancellationToken cancellationToken, int days = 1,
        string? requestedProcessType = null, DateOnly? date = null)
    {
        var processType = ProductionProcesses.Normalize(requestedProcessType);
        if(days is not (1 or 7 or 30) || !ProductionProcesses.All.Contains(processType))
            throw new ArgumentException("Unsupported overview process or period.");
        if (date is { } selectedDate)
        {
            var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().ToOffset(_plantOffset).Date);
            if (selectedDate > today || selectedDate < today.AddYears(-1))
                throw new ArgumentOutOfRangeException(nameof(date), "Select a date within the past year.");
            async Task<object> ReadDay(CancellationToken token)
            {
                await using var snapshot = await db.Database.BeginTransactionAsync(
                    System.Data.IsolationLevel.RepeatableRead, token);
                var payload = await ComputeOverviewAsync(token, 1, processType, selectedDate);
                await snapshot.CommitAsync(token);
                return payload;
            }
            return selectedDate < today && historicalCache is not null
                ? await historicalCache.GetAsync(("overview", processType, selectedDate), ReadDay, cancellationToken)
                : await ReadDay(cancellationToken);
        }
        await ResolvePendingPartTargetsAsync(db, [], cancellationToken);
        var cacheKey = $"dashboard-overview:{processType}:{days}";
        if (cache.TryGetValue(cacheKey, out object? cached) && cached is not null)
            return cached;

        var overviewLock = OverviewLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await overviewLock.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(cacheKey, out cached) && cached is not null)
                return cached;

            // Hourly-to-daily archival commits atomically; every overview query must
            // observe the same database version to avoid double/missing totals.
            await using var snapshot = await db.Database.BeginTransactionAsync(
                System.Data.IsolationLevel.RepeatableRead, cancellationToken);
            var overview = await ComputeOverviewAsync(cancellationToken, days, processType);
            await snapshot.CommitAsync(cancellationToken);
            cache.Set(cacheKey, overview, OverviewCacheDuration);
            return overview;
        }
        finally
        {
            overviewLock.Release();
        }
    }

    private async Task<object> ComputeOverviewAsync(CancellationToken cancellationToken, int days, string processType, DateOnly? date = null)
    {
        var now = timeProvider.GetUtcNow();
        var liveNow = now;
        var plantToday = date?.ToDateTime(TimeOnly.MinValue) ?? now.ToOffset(_plantOffset).Date;
        var from = new DateTimeOffset(plantToday, _plantOffset).ToUniversalTime().AddDays(1 - days);
        if (date.HasValue && from.AddDays(1) <= now)
            now = from.AddDays(1).AddTicks(-10);
        var fromPlantDate = from.ToOffset(_plantOffset).Date;
        var toPlantDate = now.ToOffset(_plantOffset).Date;
        var machines = await GetOverviewMachineRowsAsync(
            liveNow - MachineStatus.HeartbeatTimeout, processType, cancellationToken);
        var processMachineIds = await db.Machines.AsNoTracking()
            .Where(x => x.ProcessType == processType).Select(x => x.MachineId).ToListAsync(cancellationToken);
        var heartbeatCutoff = liveNow - MachineStatus.HeartbeatTimeout;
        var totalMachines = processMachineIds.Count;
        // Preserve the existing status definitions while calculating every live bucket
        // from one consistent database snapshot instead of five sequential queries.
        var liveStatusCounts = await db.MachineStates.AsNoTracking()
            .Where(x => processMachineIds.Contains(x.Machine.MachineId) && x.LastHeartbeatAt >= heartbeatCutoff)
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Online = group.Count(x => x.Status == MachineStatus.Run),
                Alarm = group.Count(x => x.Status == MachineStatus.Error),
                Maintenance = group.Count(x => x.Status == "MAINTENANCE"),
                Calculate = group.Count(x => x.Status == MachineStatus.Calculate),
                Idle = group.Count(x => x.Status == MachineStatus.Standby)
            }).SingleOrDefaultAsync(cancellationToken);
        var onlineMachines = liveStatusCounts?.Online ?? 0;
        var alarmMachines = liveStatusCounts?.Alarm ?? 0;
        var maintenanceMachines = liveStatusCounts?.Maintenance ?? 0;
        var calculateMachines = liveStatusCounts?.Calculate ?? 0;
        var idleMachines = liveStatusCounts?.Idle ?? 0;
        var machineStatus = new
        {
            total = totalMachines,
            online = onlineMachines,
            offline = Math.Max(0, totalMachines - onlineMachines - idleMachines - maintenanceMachines - calculateMachines - alarmMachines),
            idle = idleMachines,
            maintenance = maintenanceMachines,
            calculate = calculateMachines,
            alarm = alarmMachines
        };

        var runningWorkOrderWindowMinutes = Math.Max(1, timeOptions.Value.RunningWorkOrderInactivityMinutes);
        var openOrders = date.HasValue ? null :
            await ReadOpenOrdersAsync(processType, liveNow, "running", null, 1, true, cancellationToken);

        var attemptMetrics = await db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts),
                Ng = g.Sum(x => x.TestFailAttempts),
                CycleTimeTotalSeconds = g.Sum(x => x.CycleTimeTotalSeconds),
                CycleTimeSamples = g.Sum(x => x.CycleTimeSamples)
            }).SingleOrDefaultAsync(cancellationToken);
        var archivedMetrics = await db.ProductionDailySummaries.FromSqlRaw("SELECT * FROM production_daily_fallback").AsNoTracking()
            .Where(x => x.ProductionDate >= fromPlantDate &&
                x.ProductionDate <= toPlantDate && x.ProcessType == processType)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts),
                Ng = g.Sum(x => x.TestFailAttempts),
                CycleTimeTotalSeconds = g.Sum(x => x.CycleTimeTotalSeconds),
                CycleTimeSamples = g.Sum(x => x.CycleTimeSamples)
            }).SingleOrDefaultAsync(cancellationToken);

        var output = await db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .SumAsync(x => x.Output, cancellationToken);
        output += await db.ProductionDailySummaries.FromSqlRaw("SELECT * FROM production_daily_fallback").AsNoTracking()
            .Where(x => x.ProductionDate >= fromPlantDate &&
                x.ProductionDate <= toPlantDate && x.ProcessType == processType)
            .SumAsync(x => x.Output, cancellationToken);
        var rawProductionOutput = await db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .GroupBy(x => new
            {
                Year = x.BucketStart.AddHours(_plantOffset.TotalHours).Year,
                Month = x.BucketStart.AddHours(_plantOffset.TotalHours).Month,
                Day = x.BucketStart.AddHours(_plantOffset.TotalHours).Day,
                Hour = days == 1 ? x.BucketStart.AddHours(_plantOffset.TotalHours).Hour : 0
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts)
                ,Ng = g.Sum(x => x.TestFailAttempts)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToListAsync(cancellationToken);
        var archivedProductionOutput = await db.ProductionDailySummaries.FromSqlRaw("SELECT * FROM production_daily_fallback").AsNoTracking()
            .Where(x => x.ProductionDate >= fromPlantDate &&
                x.ProductionDate <= toPlantDate && x.ProcessType == processType)
            .GroupBy(x => new
            {
                x.ProductionDate.Year,
                x.ProductionDate.Month,
                x.ProductionDate.Day
            })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                Hour = 0,
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts)
                ,Ng = g.Sum(x => x.TestFailAttempts)
            }).ToListAsync(cancellationToken);
        var hourlyChart = days == 1 && archivedProductionOutput.Count == 0;
        var productionOutput = rawProductionOutput.Concat(archivedProductionOutput)
            .GroupBy(x => new { x.Year, x.Month, x.Day, Hour = hourlyChart ? x.Hour : 0 })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Pass = g.Sum(x => x.Pass),
                Fail = g.Sum(x => x.Fail)
                ,Ng = g.Sum(x => x.Ng)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToList();

        var recentResults = await ResultQueryService.VisibleResults(db)
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" && x.ResultAt >= from && x.ResultAt <= now)
            .OrderByDescending(x => x.ResultAt)
            .ThenByDescending(x => x.Id)
            .Take(4)
            .Select(x => new
            {
                x.Id, x.EventId, x.ExtensionNo,
                MachineId = x.Machine!.MachineId,
                MachineName = x.Machine!.MachineName,
                WorkOrder = x.WorkOrderRecord!.WorkOrderNumber,
                Model = db.WorkOrders.Where(workOrder => workOrder.WorkOrderNumber == x.WorkOrderRecord!.WorkOrderNumber)
                    .Select(workOrder => workOrder.Model).FirstOrDefault(),
                x.SerialNumber,
                x.Result,
                x.OperatorId,
                x.ResultAt,
                x.Shift
            }).ToListAsync(cancellationToken);

        var deliveries = await ResultQueryService.ReadDeliveryStatusesAsync(db,
            recentResults.Select(x => x.Id).ToArray(), cancellationToken);
        var recentActivity = recentResults.Select(x =>
        {
            var delivery = deliveries.GetValueOrDefault(x.Id);
            return new
            {
                x.EventId, x.ExtensionNo, x.MachineId, x.MachineName, x.WorkOrder, x.Model, x.SerialNumber,
                x.Result, x.OperatorId, x.ResultAt, x.Shift,
                mesStatus = delivery?.State, mesDetail = delivery?.Detail,
                mesLock = delivery?.LockInfo, mesDeliveryId = delivery?.Id
            };
        }).ToArray();

        var productionIssues = await db.ProductionIssues.AsNoTracking()
            .Where(x => x.ActiveKey != null && (x.ProcessType==processType || (x.ProcessType==null && processMachineIds.Contains(x.MachineId))))
            .OrderByDescending(x => x.LastSeenAt)
            .Take(5)
            .Select(x => new
            {
                x.Id,
                x.MachineId,
                x.WorkOrder,
                x.Category,
                x.Status,
                x.OccurrenceCount,
                x.ReopenedCount,
                x.FirstSeenAt,
                x.LastSeenAt,
                x.LastEventId,
                x.LastSerialNumber,
                x.LastFailureCode,
                x.LastFailureMessage,
                x.AcknowledgedAt,
                x.AcknowledgedBy,
                x.CorrectionWorkOrder,
                x.VerificationStartedAt
            }).ToListAsync(cancellationToken);
        var productionIssueCount = await db.ProductionIssues.AsNoTracking()
            .CountAsync(x => x.ActiveKey != null && (x.ProcessType==processType || (x.ProcessType==null && processMachineIds.Contains(x.MachineId))), cancellationToken);

        var pass = (attemptMetrics?.Pass ?? 0) + (archivedMetrics?.Pass ?? 0);
        var fail = (attemptMetrics?.Fail ?? 0) + (archivedMetrics?.Fail ?? 0);
        var ng = (attemptMetrics?.Ng ?? 0) + (archivedMetrics?.Ng ?? 0);
        var cycleSamples = archivedMetrics?.CycleTimeSamples ?? 0;
        var rawCycleSamples = attemptMetrics?.CycleTimeSamples ?? 0;
        var rawCycleTotal = attemptMetrics?.CycleTimeTotalSeconds ?? 0;
        // Rank every machine with production in this process, including computers
        // now assigned elsewhere. Do not rank the five recent live-machine cards.
        var outputSources = db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .Select(x => new { MachineId = x.Machine.MachineId, x.Output })
            .Concat(db.ProductionDailySummaries.FromSqlRaw("SELECT * FROM production_daily_fallback").AsNoTracking()
                .Where(x => x.ProcessType == processType && x.ProductionDate >= fromPlantDate && x.ProductionDate <= toPlantDate)
                .Select(x => new { MachineId = x.Machine.MachineId, x.Output }));
        var topMachineOutputs = await outputSources.GroupBy(x => x.MachineId)
            .Select(g => new { MachineId = g.Key, Output = g.Sum(x => x.Output) })
            .Where(x => x.Output > 0)
            .OrderByDescending(x => x.Output).ThenBy(x => x.MachineId)
            .Take(8).ToListAsync(cancellationToken);
        var topIds = topMachineOutputs.Select(x => x.MachineId).ToArray();
        var topNames = await db.Machines.AsNoTracking().Where(x => topIds.Contains(x.MachineId))
            .ToDictionaryAsync(x => x.MachineId, x => x.MachineName, cancellationToken);
        var topOutputMachines = topMachineOutputs.Select(x => new
        {
            x.MachineId,
            machineName = topNames.GetValueOrDefault(x.MachineId) ?? x.MachineId,
            x.Output
        }).ToList();
        return new
        {
            period = new { days, date, from, to = now, bucket = hourlyChart ? "hour" : "day",
                hasArchivedProduction = archivedProductionOutput.Count > 0 },
            production = new
            {
                output,
                passAttempts = pass,
                failAttempts = fail,
                testFailAttempts = ng,
                yieldPercent = pass + fail + ng == 0 ? 0 : pass * 100m / (pass + fail + ng),
                averageCycleTimeSeconds = rawCycleSamples + cycleSamples == 0 ? (decimal?)null :
                    (rawCycleTotal + (archivedMetrics?.CycleTimeTotalSeconds ?? 0)) /
                    (rawCycleSamples + cycleSamples)
            },
            machines,
            topOutputMachines,
            machineStatus,
            runningWorkOrders = openOrders?.Items ?? [],
            openWorkOrderCount = openOrders?.Total ?? 0,
            runningWorkOrderCount = openOrders?.Running ?? 0,
            runningWorkOrderWindowMinutes,
            productionIssues,
            productionIssueCount,
            productionOutput,
            recentActivity
        };
    }
}
