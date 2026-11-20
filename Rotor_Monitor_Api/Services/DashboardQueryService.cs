using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RotorMonitor.Api.Contracts;
using RotorMonitor.Api.Data;
using RotorMonitor.Api.Domain;
using RotorMonitor.Api.Options;
using RotorMonitor.Api.Validation;

namespace RotorMonitor.Api.Services;

public sealed class DashboardQueryService(
    RotorMonitorDbContext db,
    IMemoryCache cache,
    TimeProvider timeProvider,
    IOptions<TimeOptions> timeOptions)
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> OverviewLocks = new();
    private static readonly TimeSpan OverviewCacheDuration = TimeSpan.FromSeconds(2);
    private static readonly HashSet<string> TrendParameters = new(StringComparer.OrdinalIgnoreCase)
    {
        "P1_mass", "P1_Phase", "P2_mass", "P2_Phase", "ST_mass", "ST_Phase",
        "Vib1", "Vib_p1", "Vib2", "Vib_p2", "RPM_Ref", "RPM_Max", "RPM_Min"
    };
    private readonly TimeSpan _plantOffset = TimeZoneInfo
        .FindSystemTimeZoneById(timeOptions.Value.PlantTimeZoneId).BaseUtcOffset;

    public static string? ValidateRange(DashboardRangeParameters parameters)
    {
        if (parameters.ProcessType is not null && !ProductionProcesses.All.Contains(ProductionProcesses.Normalize(parameters.ProcessType)))
            return "Unsupported processType.";
        if (parameters.From is { } from && !UtcTimestampValidator.IsUtc(from))
            return "from must be a UTC timestamp ending with Z.";
        if (parameters.To is { } to && !UtcTimestampValidator.IsUtc(to))
            return "to must be a UTC timestamp ending with Z.";
        if (parameters.From > parameters.To) return "from must be earlier than or equal to to.";
        if (parameters.From is { } rangeFrom && parameters.To is { } rangeTo &&
            rangeTo - rangeFrom > TimeSpan.FromDays(366))
            return "date range cannot exceed 366 days.";
        return null;
    }

    public static string? ValidateOutput(ProductionOutputParameters parameters)
    {
        var error = ValidateRange(parameters);
        if (error is not null) return error;
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        if (bucket is not ("hour" or "day")) return "bucket must be hour or day.";
        if (bucket == "hour" && parameters.From is { } from && parameters.To is { } to &&
            to - from > TimeSpan.FromDays(7))
            return "hour bucket range cannot exceed 7 days; use day bucket for longer periods.";
        return null;
    }

    public static string? ValidateMachines(MachineDashboardQueryParameters parameters)
    {
        var error = ValidateRange(parameters);
        if (error is not null) return error;
        if (parameters.Page < 1) return "page must be at least 1.";
        if (parameters.PageSize is < 1 or > 100) return "pageSize must be between 1 and 100.";
        if (string.IsNullOrWhiteSpace(parameters.Status) || parameters.Status == "MOVED") return null;
        return MachineStatus.TryNormalize(parameters.Status, out _)
            ? null : "status must be ONLINE, OFFLINE, IDLE, MAINTENANCE, CALCULATE, or ALARM (or RUN, STANDBY, ERROR).";
    }

    public static string? ValidateWorkOrders(WorkOrderDashboardQueryParameters parameters)
    {
        if (parameters.Page < 1) return "page must be at least 1.";
        if (parameters.PageSize is < 1 or > 100) return "pageSize must be between 1 and 100.";
        if (!ProductionProcesses.All.Contains(ProductionProcesses.Normalize(parameters.ProcessType)))
            return "processType must be ACTIVE_BALANCE or AUTO_INSERT_MAGNET_RUBBER.";
        return null;
    }

    public string? ValidateParameterTrend(ParameterTrendParameters parameters)
    {
        var error = ValidateRange(parameters);
        if (error is not null) return error;
        if (!TrendParameters.Contains(parameters.Parameter.Trim())) return "unsupported measurement parameter.";
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        if (bucket is not ("hour" or "day")) return "bucket must be hour or day.";
        if (bucket == "hour" && parameters.From is { } from && parameters.To is { } to &&
            to - from > TimeSpan.FromDays(7))
            return "hour bucket range cannot exceed 7 days; use day bucket for longer periods.";
        return null;
    }

    public async Task<object> GetParameterTrendAsync(
        string machineId,
        ParameterTrendParameters parameters,
        CancellationToken cancellationToken)
    {
        var (from, to) = ResolveRange(parameters);
        var parameter = TrendParameters.Single(x => x.Equals(parameters.Parameter.Trim(), StringComparison.OrdinalIgnoreCase));
        var source = db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType) && x.Disposition == "PRODUCTION" && x.MachineId == machineId && x.ResultAt >= from && x.ResultAt <= to);
        IQueryable<ParameterTrendSample> samples = parameter switch
        {
            "P1_mass" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P1Mass }),
            "P1_Phase" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P1Phase }),
            "P2_mass" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P2Mass }),
            "P2_Phase" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.P2Phase }),
            "ST_mass" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.StMass }),
            "ST_Phase" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.StPhase }),
            "Vib1" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.Vib1 }),
            "Vib_p1" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.VibP1 }),
            "Vib2" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.Vib2 }),
            "Vib_p2" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.VibP2 }),
            "RPM_Ref" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.RpmRef }),
            "RPM_Max" => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.RpmMax }),
            _ => source.Select(x => new ParameterTrendSample { ResultAt = x.ResultAt, Value = x.BalanceDetails!.RpmMin })
        };
        samples = samples.Where(x => x.Value != null);
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        var items = await samples.GroupBy(x => new
        {
            Year = x.ResultAt.AddHours(_plantOffset.TotalHours).Year,
            Month = x.ResultAt.AddHours(_plantOffset.TotalHours).Month,
            Day = x.ResultAt.AddHours(_plantOffset.TotalHours).Day,
            Hour = bucket == "hour" ? x.ResultAt.AddHours(_plantOffset.TotalHours).Hour : 0
        })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Average = g.Average(x => x.Value),
                Minimum = g.Min(x => x.Value),
                Maximum = g.Max(x => x.Value),
                Samples = g.Count()
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToListAsync(cancellationToken);
        return new { parameter, bucket, period = new { from, to }, items };
    }

    public async Task<object> GetOverviewAsync(CancellationToken cancellationToken, int days = 1,
        string? requestedProcessType = null)
    {
        var processType = ProductionProcesses.Normalize(requestedProcessType);
        if(days is not (1 or 7 or 30) || !ProductionProcesses.All.Contains(processType))
            throw new ArgumentException("Unsupported overview process or period.");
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

    private async Task<object> ComputeOverviewAsync(CancellationToken cancellationToken, int days, string processType)
    {
        var now = timeProvider.GetUtcNow();
        var plantToday = now.ToOffset(_plantOffset).Date;
        var from = new DateTimeOffset(plantToday, _plantOffset).ToUniversalTime().AddDays(1 - days);
        var fromPlantDate = from.ToOffset(_plantOffset).Date;
        var toPlantDate = now.ToOffset(_plantOffset).Date;
        var machines = await GetOverviewMachineRowsAsync(
            now.AddMinutes(-2), processType, cancellationToken);
        var processMachineIds = await db.Machines.AsNoTracking()
            .Where(x => x.ProcessType == processType).Select(x => x.MachineId).ToListAsync(cancellationToken);
        var heartbeatCutoff = now.AddMinutes(-2);
        var totalMachines = processMachineIds.Count;
        // Preserve the existing status definitions while calculating every live bucket
        // from one consistent database snapshot instead of five sequential queries.
        var liveStatusCounts = await db.MachineStates.AsNoTracking()
            .Where(x => processMachineIds.Contains(x.MachineId) && x.LastHeartbeatAt >= heartbeatCutoff)
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Online = group.Count(x => x.Status == "RUN" || x.Status == "RUNNING" || x.Status == "ONLINE"),
                Alarm = group.Count(x => x.Status == "ERROR" || x.Status == "ALARM"),
                Maintenance = group.Count(x => x.Status == "MAINTENANCE"),
                Calculate = group.Count(x => x.Status == "CALCULATE" || x.Status == "CALCULAT"),
                Idle = group.Count(x => x.Status == "STANDBY" || x.Status == "IDLE")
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

        var activeWorkOrders = await (from process in db.WorkOrderProcessSummaries.AsNoTracking()
                                      join order in db.WorkOrders.AsNoTracking() on process.WorkOrder equals order.WorkOrderNumber
                                      where process.ProcessType == processType && process.Status == "ACTIVE" &&
                                          (process.MesPassQty ?? process.CurrentPassQty) < order.TargetQty
                                      orderby process.LastResultAt descending, order.WorkOrderNumber
                                      select new
                                      {
                                          workOrder = order.WorkOrderNumber,
                                          order.Model,
                                          order.TargetQty,
                                          ActualQty = process.MesPassQty ?? process.CurrentPassQty,
                                          LocalActualQty = process.CurrentPassQty,
                                          process.MesSyncedAt,
                                          progressPercent = order.TargetQty <= 0 ? 0 :
                                              Math.Min(100m, (process.MesPassQty ?? process.CurrentPassQty) * 100m / order.TargetQty),
                                          process.LastResultAt
                                      })
            .Take(5)
            .ToListAsync(cancellationToken);
        var activeWorkOrderNumbers = activeWorkOrders.Select(x => x.workOrder).ToList();
        var activeMachineCounts = await db.MachineStates.AsNoTracking()
            .Where(x => processMachineIds.Contains(x.MachineId) && x.CurrentWorkOrder != null &&
                activeWorkOrderNumbers.Contains(x.CurrentWorkOrder))
            .GroupBy(x => x.CurrentWorkOrder!)
            .Select(g => new { WorkOrder = g.Key, MachineCount = g.Count() })
            .ToDictionaryAsync(x => x.WorkOrder, x => x.MachineCount, cancellationToken);
        var runningWorkOrders = activeWorkOrders.Select(x => new
        {
            x.workOrder,
            x.Model,
            x.TargetQty,
            x.ActualQty,
            x.LocalActualQty,
            x.MesSyncedAt,
            x.progressPercent,
            machineCount = activeMachineCounts.GetValueOrDefault(x.workOrder),
            x.LastResultAt
        }).ToList();

        var attemptMetrics = await db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts),
                CycleTimeTotalSeconds = g.Sum(x => x.CycleTimeTotalSeconds),
                CycleTimeSamples = g.Sum(x => x.CycleTimeSamples)
            }).SingleOrDefaultAsync(cancellationToken);
        var archivedMetrics = await db.ProductionDailySummaries.AsNoTracking()
            .Where(x => x.ProductionDate >= fromPlantDate &&
                x.ProductionDate <= toPlantDate && x.ProcessType == processType)
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Pass = g.Sum(x => x.PassAttempts),
                Fail = g.Sum(x => x.FailAttempts),
                CycleTimeTotalSeconds = g.Sum(x => x.CycleTimeTotalSeconds),
                CycleTimeSamples = g.Sum(x => x.CycleTimeSamples)
            }).SingleOrDefaultAsync(cancellationToken);

        var output = await db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .SumAsync(x => x.Output, cancellationToken);
        output += await db.ProductionDailySummaries.AsNoTracking()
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
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToListAsync(cancellationToken);
        var archivedProductionOutput = await db.ProductionDailySummaries.AsNoTracking()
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
            }).ToListAsync(cancellationToken);
        var productionOutput = rawProductionOutput.Concat(archivedProductionOutput)
            .GroupBy(x => new { x.Year, x.Month, x.Day, x.Hour })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Pass = g.Sum(x => x.Pass),
                Fail = g.Sum(x => x.Fail)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToList();

        var recentActivity = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" && x.ResultAt >= from && x.ResultAt <= now)
            .OrderByDescending(x => x.ResultAt)
            .ThenByDescending(x => x.Id)
            .Take(4)
            .Select(x => new
            {
                x.EventId,
                x.MachineId,
                x.MachineName,
                x.WorkOrder,
                Model = db.WorkOrders.Where(workOrder => workOrder.WorkOrderNumber == x.WorkOrder)
                    .Select(workOrder => workOrder.Model).FirstOrDefault(),
                x.SerialNumber,
                x.Result,
                x.OperatorId,
                x.ResultAt,
                x.Shift
            }).ToListAsync(cancellationToken);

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
        var cycleSamples = archivedMetrics?.CycleTimeSamples ?? 0;
        var rawCycleSamples = attemptMetrics?.CycleTimeSamples ?? 0;
        var rawCycleTotal = attemptMetrics?.CycleTimeTotalSeconds ?? 0;
        // Rank every machine with production in this process, including computers
        // now assigned elsewhere. Do not rank the five recent live-machine cards.
        var outputSources = db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.BucketStart >= from && x.BucketStart <= now)
            .Select(x => new { x.MachineId, x.Output })
            .Concat(db.ProductionDailySummaries.AsNoTracking()
                .Where(x => x.ProcessType == processType && x.ProductionDate >= fromPlantDate && x.ProductionDate <= toPlantDate)
                .Select(x => new { x.MachineId, x.Output }));
        var topMachineOutputs = await outputSources.GroupBy(x => x.MachineId)
            .Select(g => new { MachineId = g.Key, Output = g.Sum(x => x.Output) })
            .Where(x => x.Output > 0)
            .OrderByDescending(x => x.Output).ThenBy(x => x.MachineId)
            .Take(5).ToListAsync(cancellationToken);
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
            period = new { days, from, to = now, bucket = days == 1 ? "hour" : "day" },
            production = new
            {
                output,
                passAttempts = pass,
                failAttempts = fail,
                yieldPercent = pass + fail == 0 ? 0 : pass * 100m / (pass + fail),
                averageCycleTimeSeconds = rawCycleSamples + cycleSamples == 0 ? (decimal?)null :
                    (rawCycleTotal + (archivedMetrics?.CycleTimeTotalSeconds ?? 0)) /
                    (rawCycleSamples + cycleSamples)
            },
            machines,
            topOutputMachines,
            machineStatus,
            runningWorkOrders,
            productionIssues,
            productionIssueCount,
            productionOutput,
            recentActivity
        };
    }

    public async Task<object> GetMachinesAsync(
        MachineDashboardQueryParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var (from, to) = ResolveRange(parameters);
        var search = parameters.Search?.Trim();
        var query = db.Machines.AsNoTracking();
        var processType = ProductionProcesses.Normalize(parameters.ProcessType);
        query = query.Where(x => x.ProcessType == processType || db.MachineProcessStates.Any(p => p.MachineId == x.MachineId && p.ProcessType == processType));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search}%";
            query = query.Where(machine =>
                EF.Functions.ILike(machine.MachineId, pattern) ||
                EF.Functions.ILike(machine.MachineName, pattern) ||
                (machine.Location != null && EF.Functions.ILike(machine.Location, pattern)) ||
                (machine.DeviceName != null && EF.Functions.ILike(machine.DeviceName, pattern)) ||
                (machine.GroupName != null && EF.Functions.ILike(machine.GroupName, pattern)) ||
                (machine.StationName != null && EF.Functions.ILike(machine.StationName, pattern)) ||
                (machine.LineName != null && EF.Functions.ILike(machine.LineName, pattern)) ||
                db.MachineProcessStates.Any(state => state.MachineId == machine.MachineId && state.ProcessType == processType &&
                    state.CurrentWorkOrder != null &&
                    (EF.Functions.ILike(state.CurrentWorkOrder, pattern) ||
                     db.WorkOrders.Any(workOrder => workOrder.WorkOrderNumber == state.CurrentWorkOrder &&
                         EF.Functions.ILike(workOrder.Model, pattern)))));
        }

        var allCount = await query.CountAsync(cancellationToken);
        var movedCount = await query.CountAsync(x => x.ProcessType != processType, cancellationToken);
        var activeQuery = query.Where(x => x.ProcessType == processType);
        var heartbeatCutoff = timeProvider.GetUtcNow().AddMinutes(-2);
        var onlineCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineId == machine.MachineId && state.LastHeartbeatAt >= heartbeatCutoff &&
            (state.Status == "RUN" || state.Status == "RUNNING" || state.Status == "ONLINE")), cancellationToken);
        var alarmCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineId == machine.MachineId && state.LastHeartbeatAt >= heartbeatCutoff &&
            (state.Status == "ERROR" || state.Status == "ALARM")), cancellationToken);
        var maintenanceCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineId == machine.MachineId && state.LastHeartbeatAt >= heartbeatCutoff &&
            state.Status == "MAINTENANCE"), cancellationToken);
        var calculateCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineId == machine.MachineId && state.LastHeartbeatAt >= heartbeatCutoff &&
            (state.Status == "CALCULATE" || state.Status == "CALCULAT")), cancellationToken);
        var idleCount = await activeQuery.CountAsync(machine => db.MachineStates.Any(state =>
            state.MachineId == machine.MachineId && state.LastHeartbeatAt >= heartbeatCutoff &&
            (state.Status == "STANDBY" || state.Status == "IDLE")), cancellationToken);
        var offlineCount = Math.Max(0, allCount - movedCount - onlineCount - idleCount - maintenanceCount - calculateCount - alarmCount);
        if (parameters.Status == "MOVED") query = query.Where(x => x.ProcessType != processType);
        else if (!string.IsNullOrWhiteSpace(parameters.Status)) query = activeQuery;

        var normalizedStatus = MachineStatus.TryNormalize(parameters.Status, out var status) ? status : null;
        if (normalizedStatus == MachineStatus.Run)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineId == machine.MachineId &&
                state.LastHeartbeatAt >= heartbeatCutoff &&
                (state.Status == "RUN" || state.Status == "RUNNING" || state.Status == "ONLINE")));
        else if (normalizedStatus == MachineStatus.Error)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineId == machine.MachineId &&
                state.LastHeartbeatAt >= heartbeatCutoff &&
                (state.Status == "ERROR" || state.Status == "ALARM")));
        else if (normalizedStatus == MachineStatus.Maintenance)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineId == machine.MachineId &&
                state.LastHeartbeatAt >= heartbeatCutoff && state.Status == "MAINTENANCE"));
        else if (normalizedStatus == MachineStatus.Calculate)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineId == machine.MachineId &&
                state.LastHeartbeatAt >= heartbeatCutoff && (state.Status == "CALCULATE" || state.Status == "CALCULAT")));
        else if (normalizedStatus == MachineStatus.Standby)
            query = query.Where(machine => db.MachineStates.Any(state => state.MachineId == machine.MachineId &&
                state.LastHeartbeatAt >= heartbeatCutoff &&
                (state.Status == "STANDBY" || state.Status == "IDLE")));
        else if (normalizedStatus == MachineStatus.Offline)
            query = query.Where(machine => !db.MachineStates.Any(state => state.MachineId == machine.MachineId) ||
                db.MachineStates.Any(state => state.MachineId == machine.MachineId &&
                    (state.LastHeartbeatAt < heartbeatCutoff || state.Status == "OFFLINE")));

        var total = await query.CountAsync(cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)parameters.PageSize));
        var machineIds = await query.OrderBy(x => x.MachineId)
            .Skip((parameters.Page - 1) * parameters.PageSize).Take(parameters.PageSize)
            .Select(x => x.MachineId).ToListAsync(cancellationToken);
        var items = await GetMachineRowsAsync(from, to, machineIds, cancellationToken, processType,parameters.Summary);
        return new
        {
            generatedAt = timeProvider.GetUtcNow(),
            period = new { from, to },
            page = parameters.Page,
            pageSize = parameters.PageSize,
            total,
            totalPages,
            counts = new { all = allCount, current = allCount - movedCount, moved = movedCount, online = onlineCount, offline = offlineCount, idle = idleCount, maintenance = maintenanceCount, calculate = calculateCount, alarm = alarmCount },
            items
        };
    }

    public async Task<object> GetWorkOrdersAsync(
        WorkOrderDashboardQueryParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,cancellationToken);
        var processType = ProductionProcesses.Normalize(parameters.ProcessType);
        var search = parameters.Search?.Trim();
        // Scope at the database boundary. A WO may run at Balance and Insert at the
        // same time, while MachineState itself intentionally has no ProcessType.
        var scopedStates =
            from state in db.MachineStates.AsNoTracking()
            join machine in db.Machines.AsNoTracking() on state.MachineId equals machine.MachineId
            where machine.ProcessType == processType && state.CurrentWorkOrder != null
            select new { State = state, Machine = machine };

        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{search}%";
            scopedStates = scopedStates.Where(item =>
                EF.Functions.ILike(item.State.CurrentWorkOrder!, pattern) ||
                db.WorkOrders.Any(workOrder =>
                    workOrder.WorkOrderNumber == item.State.CurrentWorkOrder &&
                    EF.Functions.ILike(workOrder.Model, pattern)) ||
                EF.Functions.ILike(item.Machine.MachineId, pattern) ||
                EF.Functions.ILike(item.Machine.MachineName, pattern));
        }

        var query = scopedStates.Select(item => item.State.CurrentWorkOrder!).Distinct();
        var total = await query.CountAsync(cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)parameters.PageSize));
        var workOrderNumbers = await query.OrderBy(number => number)
            .Skip((parameters.Page - 1) * parameters.PageSize)
            .Take(parameters.PageSize)
            .ToListAsync(cancellationToken);

        var states = await scopedStates
            .Where(item => workOrderNumbers.Contains(item.State.CurrentWorkOrder!))
            .Select(item => new
            {
                item.State.MachineId,
                item.Machine.MachineName,
                item.State.CurrentWorkOrder,
                item.State.Status,
                item.State.StatusMessage,
                item.State.ProgramVersion,
                item.State.LastHeartbeatAt
            })
            .ToListAsync(cancellationToken);
        var workOrders = await db.WorkOrders.AsNoTracking()
            .Where(workOrder => workOrderNumbers.Contains(workOrder.WorkOrderNumber))
            .ToDictionaryAsync(workOrder => workOrder.WorkOrderNumber, cancellationToken);
        var actualByWorkOrder = await WorkOrderGroupQuery.LoadAsync(db, workOrderNumbers.ToArray(), processType, cancellationToken);
        var heartbeatCutoff = timeProvider.GetUtcNow().AddMinutes(-2);

        var items = workOrderNumbers.Select(number =>
        {
            workOrders.TryGetValue(number, out var workOrder);
            actualByWorkOrder.TryGetValue(number, out var quantities);
            var assignedMachines = states.Where(state => state.CurrentWorkOrder == number)
                .OrderBy(state => state.MachineId)
                .Select(state =>
                {
                    return new
                    {
                        machineId = state.MachineId,
                        machineName = state.MachineName,
                        status = EffectiveStatus(state.Status, state.LastHeartbeatAt, heartbeatCutoff),
                        message = state.StatusMessage,
                        programVersion = state.ProgramVersion,
                        lastHeartbeatAt = state.LastHeartbeatAt
                    };
                }).ToList();
            return new
            {
                workOrder = number,
                model = workOrder?.Model,
                targetQty = workOrder?.TargetQty ?? 0,
                actualQty = quantities?.ActualQty,
                knownMesQty = quantities?.KnownMesQty ?? 0,
                groups = quantities?.Groups ?? [],
                historyReady = quantities?.HistoryReady ?? false,
                localActualQty = quantities?.LocalActualQty ?? 0,
                quantitySource = quantities?.ActualQty != null ? "MES" : "PENDING",
                mesSyncedAt = quantities?.Groups.Min(x => x.MesSyncedAt),
                mesSyncFailed = quantities?.Groups.Any(x => x.MesSyncError != null) ?? false,
                machineCount = assignedMachines.Count,
                onlineCount = assignedMachines.Count(machine => machine.status == MachineStatus.Run),
                offlineCount = assignedMachines.Count(machine => machine.status == MachineStatus.Offline),
                idleCount = assignedMachines.Count(machine => machine.status == MachineStatus.Standby),
                maintenanceCount = assignedMachines.Count(machine => machine.status == MachineStatus.Maintenance),
                calculateCount = assignedMachines.Count(machine => machine.status == MachineStatus.Calculate),
                alarmCount = assignedMachines.Count(machine => machine.status == MachineStatus.Error),
                machines = assignedMachines
            };
        }).ToList();

        return new
        {
            generatedAt = timeProvider.GetUtcNow(),
            page = parameters.Page,
            pageSize = parameters.PageSize,
            total,
            totalPages,
            items
        };
    }

    public async Task<object> GetProductionOutputAsync(
        ProductionOutputParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot=db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,cancellationToken):null;
        var (from, to) = ResolveRange(parameters);
        var bucket = parameters.Bucket.Trim().ToLowerInvariant();
        var query = db.ProductionHourlySummaries.AsNoTracking()
            .Where(x => x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType) &&
                x.BucketStart >= from && x.BucketStart <= to);
        if (!string.IsNullOrWhiteSpace(parameters.MachineId))
        {
            var machineId = parameters.MachineId.Trim();
            query = query.Where(x => x.MachineId == machineId);
        }

        var hourly = await query.GroupBy(x => new
        {
            Year = x.BucketStart.AddHours(_plantOffset.TotalHours).Year,
            Month = x.BucketStart.AddHours(_plantOffset.TotalHours).Month,
            Day = x.BucketStart.AddHours(_plantOffset.TotalHours).Day,
            Hour = bucket == "hour" ? x.BucketStart.AddHours(_plantOffset.TotalHours).Hour : 0
        })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Pass = g.Sum(x => x.PassAttempts),
                Output = g.Sum(x => x.Output),
                Fail = g.Sum(x => x.FailAttempts)
            }).ToListAsync(cancellationToken);
        var fromDate = from.ToOffset(_plantOffset).Date;
        var toDate = to.ToOffset(_plantOffset).Date;
        var archived = await db.ProductionDailySummaries.AsNoTracking()
            .Where(x => x.ProductionDate >= fromDate && x.ProductionDate <= toDate &&
                x.ProcessType == ProductionProcesses.Normalize(parameters.ProcessType) &&
                (string.IsNullOrWhiteSpace(parameters.MachineId) || x.MachineId == parameters.MachineId.Trim()))
            .GroupBy(x => new { x.ProductionDate.Year, x.ProductionDate.Month, x.ProductionDate.Day })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                Hour = 0,
                Pass = g.Sum(x => x.PassAttempts),
                Output = g.Sum(x => x.Output),
                Fail = g.Sum(x => x.FailAttempts)
            }).ToListAsync(cancellationToken);
        var items = hourly.Concat(archived)
            .GroupBy(x => new { x.Year, x.Month, x.Day, Hour = bucket == "hour" ? x.Hour : 0 })
            .Select(g => new
            {
                g.Key.Year,
                g.Key.Month,
                g.Key.Day,
                g.Key.Hour,
                Pass = g.Sum(x => x.Pass),
                Output = g.Sum(x => x.Output),
                Fail = g.Sum(x => x.Fail)
            })
            .OrderBy(x => x.Year).ThenBy(x => x.Month).ThenBy(x => x.Day).ThenBy(x => x.Hour)
            .ToList();

        return new { generatedAt = timeProvider.GetUtcNow(), period = new { from, to }, bucket, items };
    }

    public async Task<object?> GetMachineSummaryAsync(
        string machineId,
        DashboardRangeParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken) : null;
        var machine = await db.Machines.AsNoTracking()
            .SingleOrDefaultAsync(x => x.MachineId == machineId, cancellationToken);
        if (machine is null) return null;
        var state = await db.MachineStates.AsNoTracking()
            .SingleOrDefaultAsync(x => x.MachineId == machineId, cancellationToken);
        var processType = parameters.ProcessType is null ? machine.ProcessType : ProductionProcesses.Normalize(parameters.ProcessType);
        var profile = await db.MachineProcessStates.AsNoTracking().SingleOrDefaultAsync(
            x => x.MachineId == machineId && x.ProcessType == processType, cancellationToken);
        var hasCurrentProduction = processType == machine.ProcessType && state?.CurrentWorkOrder is not null;
        var currentWorkOrder = hasCurrentProduction ? state!.CurrentWorkOrder : profile?.CurrentWorkOrder;
        var currentCycleTimes = await CurrentWorkOrderCycleTime.ReadAsync(db,
            new Dictionary<string,string?> { [machineId] = currentWorkOrder }, processType, cancellationToken);
        var (from, to) = ResolveRange(parameters);
        MachinePeriodMetric? attempts;
        int output;
        if(parameters.Summary && MachinePeriodMetrics.CanUse(from,to,timeProvider.GetUtcNow(),_plantOffset)) {
            var metrics=await MachinePeriodMetrics.ReadAsync(db,[machineId],processType,from,to,_plantOffset,cancellationToken);
            metrics.TryGetValue(machineId,out attempts);
            output=attempts?.Output??0;
        } else {
        attempts = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" &&
                x.MachineId == machineId && x.ResultAt >= from && x.ResultAt <= to)
            .GroupBy(_ => 1)
            .Select(g => new MachinePeriodMetric
            {
                Total = g.Count(),
                Pass = g.Count(x => x.Result == "PASS"),
                Fail = g.Count(x => x.Result == "FAIL"),
                AverageCycleTimeSeconds = g.Average(x => x.CycleTimeSeconds),
                AverageRpm = g.Average(x => x.BalanceDetails!.RpmRef),
                LastResultAt = g.Max(x => x.ResultAt)
            }).SingleOrDefaultAsync(cancellationToken);
        output = await db.SerialLatestResults.AsNoTracking()
            .CountAsync(x => x.ProcessType == processType && x.MachineId == machineId && x.Result == "PASS" &&
                x.ResultAt >= from && x.ResultAt <= to, cancellationToken);
        }
        var latestResult = currentWorkOrder is null ? null :
            await db.ProductionResultEvents.AsNoTracking()
                .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" && x.MachineId == machineId && x.WorkOrder == currentWorkOrder)
                .OrderByDescending(x => x.ResultAt).ThenByDescending(x => x.Id)
                .Select(x => new { x.PartNo, x.PartName, x.SerialNumber, x.ResultAt, x.OperationCode })
                .FirstOrDefaultAsync(cancellationToken);
        var workOrderEntity = currentWorkOrder is null ? null :
            await db.WorkOrders.AsNoTracking().SingleOrDefaultAsync(
                x => x.WorkOrderNumber == currentWorkOrder, cancellationToken);
        var processSummary = currentWorkOrder is null ? null :
            await db.WorkOrderProcessSummaries.AsNoTracking()
                .Where(x => x.WorkOrder == currentWorkOrder && x.ProcessType == processType &&
                    (latestResult == null || x.OperationCode == latestResult.OperationCode))
                .OrderByDescending(x => x.LastResultAt)
                .FirstOrDefaultAsync(cancellationToken);
        var localActualQty = processSummary?.CurrentPassQty ?? 0;
        var actualQty = processSummary?.MesPassQty ?? localActualQty;
        var workOrder = workOrderEntity is null ? null : new
        {
            workOrder = workOrderEntity.WorkOrderNumber,
            workOrderEntity.Model,
            partNo = latestResult?.PartNo,
            partName = latestResult?.PartName,
            latestSerialNumber = latestResult?.SerialNumber,
            latestResultAt = latestResult?.ResultAt,
            averageCycleTimeSeconds = currentCycleTimes.GetValueOrDefault(machineId),
            workOrderEntity.TargetQty,
            actualQty,
            localActualQty,
            mesGroupName = processSummary?.MesGroupName,
            mesSyncedAt = processSummary?.MesSyncedAt,
            mesPassQty = processSummary?.MesPassQty,
            mesSyncError = processSummary?.MesSyncError,
            remainingQty = Math.Max(workOrderEntity.TargetQty - actualQty, 0),
            progressPercent = workOrderEntity.TargetQty == 0 ? 0 : actualQty * 100m / workOrderEntity.TargetQty,
            status = processSummary?.Status ?? workOrderEntity.Status
        };
        var pass = attempts?.Pass ?? 0;
        var fail = attempts?.Fail ?? 0;
        var offlineBefore = timeProvider.GetUtcNow().AddMinutes(-2);
        return new
        {
            generatedAt = timeProvider.GetUtcNow(),
            period = new { from, to },
            machine = new
            {
                machine.MachineId,
                machine.MachineName,
                machine.DeviceName,
                processType,
                currentProcessType = machine.ProcessType,
                hasCurrentProduction,
                machine.ProcessChangedAt,
                groupName = hasCurrentProduction ? machine.GroupName : profile?.GroupName,
                lineName = hasCurrentProduction ? machine.LineName : profile?.LineName,
                stationName = hasCurrentProduction ? machine.StationName : profile?.StationName,
                machine.MacAddress,
                machine.Location,
                status = EffectiveStatus(state?.Status, state?.LastHeartbeatAt, offlineBefore),
                statusMessage = state?.StatusMessage,
                currentWorkOrder,
                programVersion = hasCurrentProduction ? state!.ProgramVersion : profile?.ProgramVersion,
                currentOperatorId = hasCurrentProduction ? state!.CurrentOperatorId : profile?.CurrentOperatorId,
                state?.LastHeartbeatAt,
                machine.LastSeenAt
            },
            production = new
            {
                output,
                totalAttempts = attempts?.Total ?? 0,
                passAttempts = pass,
                failAttempts = fail,
                yieldPercent = pass + fail == 0 ? 0 : pass * 100m / (pass + fail),
                attempts?.AverageCycleTimeSeconds,
                attempts?.AverageRpm,
                attempts?.LastResultAt
            },
            workOrder
        };
    }

    public async Task<object?> GetMachineDashboardAsync(
        string machineId,
        DashboardRangeParameters parameters,
        CancellationToken cancellationToken)
    {
        await using var snapshot = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
        var summary = await GetMachineSummaryAsync(machineId, parameters, cancellationToken);
        if (summary is null) return null;

        var bucket = parameters.From is { } from && parameters.To is { } to &&
                     to - from > TimeSpan.FromDays(1)
            ? "day"
            : "hour";
        var processType = parameters.ProcessType is null
            ? await db.Machines.AsNoTracking().Where(x => x.MachineId == machineId).Select(x => x.ProcessType).SingleAsync(cancellationToken)
            : ProductionProcesses.Normalize(parameters.ProcessType);
        var productionOutput = await GetProductionOutputAsync(new ProductionOutputParameters
        {
            MachineId = machineId,
            ProcessType = processType,
            From = parameters.From,
            To = parameters.To,
            Bucket = bucket
        }, cancellationToken);

        return new { summary, productionOutput };
    }

    public async Task<object?> GetWorkOrderSummaryAsync(
        string workOrderNumber,
        string? requestedProcessType,
        CancellationToken cancellationToken)
    {
        await using var snapshot = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken) : null;
        var processType = ProductionProcesses.Normalize(requestedProcessType);
        var workOrder = await db.WorkOrders.AsNoTracking()
            .SingleOrDefaultAsync(x => x.WorkOrderNumber == workOrderNumber, cancellationToken);
        if (workOrder is null) return null;
        var liveMachineIds = db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" &&
                x.WorkOrder == workOrderNumber).Select(x => x.MachineId);
        var archivedMachineIds = db.ProductionDailySummaries.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.WorkOrder == workOrderNumber).Select(x => x.MachineId);
        var machineIds = await liveMachineIds.Union(archivedMachineIds)
            .OrderBy(x => x).ToListAsync(cancellationToken);
        var machineNames = await db.Machines.AsNoTracking()
            .Where(x => machineIds.Contains(x.MachineId))
            .ToDictionaryAsync(x => x.MachineId, x => x.MachineName, cancellationToken);
        var liveOutputs = await db.SerialLatestResults.AsNoTracking()
            .Where(x => x.WorkOrder == workOrderNumber && x.ProcessType == processType && x.Result == "PASS")
            .GroupBy(x => x.MachineId)
            .Select(g => new { MachineId = g.Key, Output = g.Count() })
            .ToDictionaryAsync(x => x.MachineId, x => x.Output, cancellationToken);
        var archivedOutputs = await db.ProductionDailySummaries.AsNoTracking()
            .Where(x => x.WorkOrder == workOrderNumber && x.ProcessType == processType)
            .GroupBy(x => x.MachineId)
            .Select(g => new { MachineId = g.Key, Output = g.Sum(x => x.Output) })
            .ToDictionaryAsync(x => x.MachineId, x => x.Output, cancellationToken);
        var shifts = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.WorkOrder == workOrderNumber &&
                x.Disposition == "PRODUCTION")
            .GroupBy(x => x.Shift)
            .Select(x => new
            {
                shift = x.Key,
                attempts = x.Count(),
                passAttempts = x.Count(result => result.Result == "PASS"),
                failAttempts = x.Count(result => result.Result == "FAIL")
            }).OrderBy(x => x.shift).ToListAsync(cancellationToken);
        var process = await db.WorkOrderProcessSummaries.AsNoTracking().Where(x =>
            x.WorkOrder == workOrderNumber && x.ProcessType == processType)
            .OrderByDescending(x => x.LastResultAt).FirstOrDefaultAsync(cancellationToken);
        if (process is null) return null;
        var attemptTotal = process.PassAttemptQty + process.FailAttemptQty;
        return new
        {
            workOrder = workOrder.WorkOrderNumber,
            workOrder.Model,
            workOrder.TargetQty,
            actualQty = process.MesPassQty ?? process.CurrentPassQty,
            localActualQty = process.CurrentPassQty,
            remainingQty = Math.Max(workOrder.TargetQty - (process.MesPassQty ?? process.CurrentPassQty), 0),
            progressPercent = workOrder.TargetQty == 0 ? 0 : (process.MesPassQty ?? process.CurrentPassQty) * 100m / workOrder.TargetQty,
            process.MesGroupName,
            process.MesPassQty,
            process.MesSyncedAt,
            process.MesSyncError,
            process.CurrentPassQty,
            process.CurrentFailQty,
            process.PassAttemptQty,
            process.FailAttemptQty,
            yieldPercent = attemptTotal == 0 ? 0 : process.PassAttemptQty * 100m / attemptTotal,
            process.Status,
            process.ProcessType,
            process.OperationCode,
            process.FirstResultAt,
            process.LastResultAt,
            process.CompletedAt,
            process.PurgeAfter,
            process.CompletionSource,
            process.CompletedBy,
            process.CompletionNote,
            process.UpdatedAt,
            durationSeconds = process.FirstResultAt is null || process.LastResultAt is null
                ? (double?)null
                : (process.LastResultAt.Value - process.FirstResultAt.Value).TotalSeconds,
            machines = machineIds,
            machineDetails = machineIds.Select(id => new
            {
                machineId = id,
                machineName = machineNames.GetValueOrDefault(id),
                output = liveOutputs.GetValueOrDefault(id) + archivedOutputs.GetValueOrDefault(id)
            }).ToList(),
            shifts
        };
    }

    private async Task<List<OverviewMachineRow>> GetOverviewMachineRowsAsync(
        DateTimeOffset offlineBefore,
        string processType,
        CancellationToken cancellationToken)
    {
        var machines = await (from machine in db.Machines.AsNoTracking()
                              join state in db.MachineStates.AsNoTracking() on machine.MachineId equals state.MachineId
                              where machine.ProcessType == processType
                              orderby state.LastHeartbeatAt descending, machine.MachineId
                              select new { machine.MachineId, machine.MachineName })
            .Take(5)
            .ToListAsync(cancellationToken);
        var machineIds = machines.Select(x => x.MachineId).ToList();
        var states = await db.MachineStates.AsNoTracking()
            .Where(x => machineIds.Contains(x.MachineId))
            .Select(x => new
            {
                x.MachineId,
                x.Status,
                x.StatusMessage,
                x.CurrentWorkOrder,
                x.LastHeartbeatAt
            }).ToDictionaryAsync(x => x.MachineId, cancellationToken);
        return machines.Select(machine =>
        {
            states.TryGetValue(machine.MachineId, out var state);
            return new OverviewMachineRow(machine.MachineId, machine.MachineName,
                EffectiveStatus(state?.Status, state?.LastHeartbeatAt, offlineBefore),
                state?.StatusMessage, state?.LastHeartbeatAt, state?.CurrentWorkOrder);
        }).ToList();
    }

    private static string EffectiveStatus(
        string? status,
        DateTimeOffset? lastHeartbeatAt,
        DateTimeOffset offlineBefore) =>
        lastHeartbeatAt is null || lastHeartbeatAt < offlineBefore
            ? MachineStatus.Offline
            : MachineStatus.NormalizeOrStandby(status);

    private async Task<List<MachineDashboardRow>> GetMachineRowsAsync(
        DateTimeOffset from,
        DateTimeOffset to,
        IReadOnlyCollection<string> machineIds,
        CancellationToken cancellationToken,
        string processType,bool summary)
    {
        var machines = await db.Machines.AsNoTracking().Where(x => machineIds.Contains(x.MachineId)).OrderBy(x => x.MachineId)
            .Select(x => new { x.MachineId, x.MachineName, x.DeviceName, x.Location, x.ProcessType })
            .ToListAsync(cancellationToken);
        var states = await db.MachineStates.AsNoTracking()
            .Where(x => machineIds.Contains(x.MachineId))
            .Select(x => new { x.MachineId, x.Status, x.StatusMessage, x.LastHeartbeatAt })
            .ToDictionaryAsync(x => x.MachineId, cancellationToken);
        var profiles = await db.MachineProcessStates.AsNoTracking()
            .Where(x => machineIds.Contains(x.MachineId) && x.ProcessType == processType)
            .Select(x => new { x.MachineId, x.CurrentWorkOrder })
            .ToDictionaryAsync(x => x.MachineId, cancellationToken);
        var currentOrders = profiles.Values.Select(x => x.CurrentWorkOrder).Where(x => x != null).Distinct().ToArray();
        var currentCycleTimes = await CurrentWorkOrderCycleTime.ReadAsync(db,
            machines.ToDictionary(x => x.MachineId, x => x.ProcessType == processType
                ? profiles.GetValueOrDefault(x.MachineId)?.CurrentWorkOrder : null), processType, cancellationToken);
        var orderSummaries = await db.WorkOrderProcessSummaries.AsNoTracking()
            .Where(x => currentOrders.Contains(x.WorkOrder) && x.ProcessType == processType)
            .OrderByDescending(x => x.LastResultAt)
            .Select(x => new WorkOrderProcessSummary { WorkOrder=x.WorkOrder,
                CurrentPassQty=x.CurrentPassQty, MesPassQty=x.MesPassQty,
                MesSyncedAt=x.MesSyncedAt, MesSyncError=x.MesSyncError == null ? null : "failed" })
            .ToListAsync(cancellationToken);
        var orderTargets = await db.WorkOrders.AsNoTracking()
            .Where(x => currentOrders.Contains(x.WorkOrderNumber))
            .ToDictionaryAsync(x => x.WorkOrderNumber, x => x.TargetQty, cancellationToken);
        Dictionary<string,MachinePeriodMetric> metrics;
        Dictionary<string,int> outputs;
        if(summary && MachinePeriodMetrics.CanUse(from,to,timeProvider.GetUtcNow(),_plantOffset)) {
            metrics=await MachinePeriodMetrics.ReadCardsAsync(db,machineIds.ToArray(),processType,from,to,_plantOffset,cancellationToken);
            outputs=metrics.ToDictionary(item=>item.Key,item=>item.Value.Output);
        } else {
        metrics = await db.ProductionResultEvents.AsNoTracking()
            .Where(x => x.ProcessType == processType && x.Disposition == "PRODUCTION" && machineIds.Contains(x.MachineId) && x.ResultAt >= from && x.ResultAt <= to)
            .GroupBy(x => x.MachineId)
            .Select(g => new MachinePeriodMetric
            {
                MachineId = g.Key,
                AverageCycleTimeSeconds = g.Average(x => x.CycleTimeSeconds),
                AverageRpm = processType == ProductionProcesses.ActiveBalance ? null : g.Average(x => x.BalanceDetails!.RpmRef)
            }).ToDictionaryAsync(x => x.MachineId, cancellationToken);
        outputs = await db.SerialLatestResults.AsNoTracking()
            .Where(x => x.ProcessType == processType && machineIds.Contains(x.MachineId) && x.Result == "PASS" && x.ResultAt >= from && x.ResultAt <= to)
            .GroupBy(x => x.MachineId)
            .Select(g => new { MachineId = g.Key, Output = g.Count() })
            .ToDictionaryAsync(x => x.MachineId, x => x.Output, cancellationToken);
        }

        return machines.Select(machine =>
        {
            states.TryGetValue(machine.MachineId, out var state);
            profiles.TryGetValue(machine.MachineId, out var profile);
            metrics.TryGetValue(machine.MachineId, out var metric);
            outputs.TryGetValue(machine.MachineId, out var output);
            return new MachineDashboardRow(
                machine.MachineId,
                machine.MachineName,
                machine.DeviceName,
                machine.ProcessType == processType ? MachineStatus.NormalizeOrStandby(state?.Status) : "MOVED",
                state?.StatusMessage,
                profile?.CurrentWorkOrder,
                state?.LastHeartbeatAt,
                output,
                currentCycleTimes.GetValueOrDefault(machine.MachineId),
                metric?.AverageRpm,
                machine.Location,
                machine.ProcessType,
                profile?.CurrentWorkOrder is string wo && machine.ProcessType == processType
                    ? CreateMachineWorkOrder(wo, orderSummaries.FirstOrDefault(x => x.WorkOrder == wo), orderTargets.GetValueOrDefault(wo)) : null);
        }).ToList();
    }

    private static MachineWorkOrder CreateMachineWorkOrder(string wo, WorkOrderProcessSummary? summary, int target) =>
        new(wo, summary?.MesPassQty ?? summary?.CurrentPassQty ?? 0, target,
            summary?.MesPassQty != null ? "MES" : "Local PASS", summary?.MesSyncedAt, summary?.MesSyncError != null);

    private sealed record MachineWorkOrder(string WorkOrder, int ActualQty, int TargetQty,
        string Source, DateTimeOffset? MesSyncedAt, bool MesSyncFailed);

    private (DateTimeOffset From, DateTimeOffset To) ResolveRange(DashboardRangeParameters parameters)
    {
        var to = parameters.To ?? timeProvider.GetUtcNow();
        return (parameters.From ?? to.AddHours(-24), to);
    }

    private sealed class ParameterTrendSample
    {
        public DateTimeOffset ResultAt { get; init; }
        public decimal? Value { get; init; }
    }

    private sealed record MachineDashboardRow(
        string MachineId,
        string MachineName,
        string? DeviceName,
        string Status,
        string? StatusMessage,
        string? CurrentWorkOrder,
        DateTimeOffset? LastHeartbeatAt,
        int Output,
        decimal? AverageCycleTimeSeconds,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        decimal? AverageRpm,
        string? Location,
        string CurrentProcessType,
        MachineWorkOrder? CurrentJob = null);

    private sealed record OverviewMachineRow(
        string MachineId,
        string MachineName,
        string Status,
        string? StatusMessage,
        DateTimeOffset? LastHeartbeatAt,
        string? CurrentWorkOrder);
}
